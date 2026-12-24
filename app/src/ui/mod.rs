//! The CPUI application: the event loop, the tray icon, the engine behind
//! it, and the popup and Settings windows.

pub mod components;
pub mod placement;
pub mod popup;
pub mod popup_window;
pub mod settings;
pub mod theme;

use self::{
    placement::Anchor,
    popup_window::PopupWindow,
    settings::{Page, Settings},
    theme::{Accent, Look},
};
use crate::{
    activation::Activation,
    engine::{Engine, EngineEvent},
    geometry::Point,
    popup_policy::{PopupToggleAction, Trigger},
    protocol::Command,
    station::{Station, Trouble},
    windows::{
        appearance,
        icon::{self, NotifyIcon},
        popup::{NativePopup, cursor, double_click_time},
        shell, startup,
        window::{EventQueue, HiddenWindow, ICON_CALLBACK, ICON_ID, NativeEvent, allow_foreground},
    },
};
use cpui::{
    App, AppControl, Options, Ui, Waker, Window,
    raw_window_handle::{HasWindowHandle, RawWindowHandle},
};
use std::{cell::RefCell, collections::HashMap, rc::Rc, time::Instant};

const APP_TITLE: &str = "SteamStation";

/// What a view asks the application to do.
#[derive(Clone, Debug, PartialEq, Eq)]
pub enum Action {
    Send(Command),
    OpenSettings(Page),
    CloseSettings,
    SetStartup(bool),
    OpenWindowsSettings(&'static str),
    Exit,
}

fn popup_window() -> Window {
    Window::named("popup")
}

fn settings_window() -> Window {
    Window::named("settings")
}

/// Options every window shares: the look's themes and fonts.
fn window_options(title: impl Into<String>, look: &Look) -> Options {
    let (light, dark) = look.themes();
    Options::new(title)
        .themes(light, dark)
        .fonts(look.font_set())
}

/// The popup: no frame or taskbar button, never resized by the user, and
/// placed by [`PopupWindow`] rather than by CPUI, which also fits its height
/// to the content before it first shows.
fn popup_options(look: &Look) -> Options {
    window_options(APP_TITLE, look)
        .size(look.sizes.popup_width, look.sizes.popup_width)
        .decorations(false)
        .always_on_top(true)
        .skip_taskbar(true)
        .resizable(false)
}

fn settings_options(look: &Look) -> Options {
    let (width, height) = look.sizes.settings_window;
    let (min_width, min_height) = look.sizes.settings_min;
    window_options(format!("{APP_TITLE} Settings"), look)
        .size(width, height)
        .min_size(min_width, min_height)
        .resizable(true)
}

/// Runs the tray app until Exit, starting with what this launch asked for.
pub fn run(activation: Activation) -> Result<(), String> {
    let failure = Rc::new(RefCell::new(None));
    let app = TrayApp {
        native: None,
        failure: Rc::clone(&failure),
        station: Station::default(),
        waiting: vec![activation],
        actions: Vec::new(),
        look: system_look(),
        look_revision: 0,
        applied: HashMap::new(),
        popup: PopupWindow::new(double_click_time()),
        settings: None,
        settings_anchor: None,
        settings_focused: false,
        startup: false,
    };
    let options = window_options(APP_TITLE, &app.look);
    cpui::run_in_background(options, app)
        .map_err(|error| format!("The windows could not be shown: {error}"))?;
    failure.borrow_mut().take().map_or(Ok(()), Err)
}

/// What needs the event loop to be running before it can start. The icon goes
/// before its window, and the engine last: it may take a while to finish.
struct Native {
    icon: NotifyIcon,
    window: HiddenWindow,
    events: EventQueue,
    engine: Engine,
}

impl Native {
    fn start(waker: &Waker) -> Result<Self, String> {
        let wake = waker.clone();
        let events = EventQueue::new(move || wake.wake());
        let window = HiddenWindow::create(events.clone())
            .map_err(|error| format!("SteamStation could not start: {error}"))?;
        let wake = waker.clone();
        Ok(Self {
            icon: NotifyIcon::new(window.handle(), ICON_ID, ICON_CALLBACK),
            window,
            events,
            engine: Engine::start(move || wake.wake()),
        })
    }

    fn notify(&self, trouble: &Trouble) {
        self.icon.notify(trouble.title, &trouble.text);
    }

    fn send(&self, command: &Command) {
        // The engine brings Big Picture to the front, which only a program
        // the user has just used may do.
        if *command == Command::EnterPlay
            && let Some(process) = self.engine.process_id()
        {
            allow_foreground(process);
        }
        self.engine.send(command);
    }
}

struct TrayApp {
    native: Option<Native>,
    failure: Rc<RefCell<Option<String>>>,
    station: Station,
    /// Requests of launches that wait for the engine's first state.
    waiting: Vec<Activation>,
    /// What the windows asked for, handled in the next `update`.
    actions: Vec<Action>,
    look: Look,
    /// Counts look changes, so each window applies a new look once.
    look_revision: u64,
    applied: HashMap<Window, u64>,
    popup: PopupWindow,
    /// The Settings window's state while it is open.
    settings: Option<Settings>,
    /// The popup's anchor when it asked for Settings, so that a new Settings
    /// window opens on the icon's monitor. Taken as the window is placed.
    settings_anchor: Option<Anchor>,
    settings_focused: bool,
    /// Whether SteamStation starts with Windows, as last read.
    startup: bool,
}

impl TrayApp {
    fn send(&self, command: &Command) {
        if let Some(native) = &self.native {
            native.send(command);
        }
    }

    fn exit(&mut self, app: &mut AppControl<'_>) {
        self.settings_closed();
        if let Some(native) = &mut self.native {
            native.icon.remove();
        }
        // The engine may take a while to stop, which would leave them frozen.
        for window in [popup_window(), settings_window()] {
            if app.windows().contains(&window) {
                app.hide_window(window);
            }
        }
        app.quit();
    }

    fn open_settings(&mut self, app: &mut AppControl<'_>, page: Page, anchor: Option<Anchor>) {
        if app.windows().contains(&settings_window()) {
            if let Some(settings) = &mut self.settings
                && page != Page::Overview
            {
                settings.page = page;
            }
            return app.focus_window(settings_window());
        }
        self.settings = Some(Settings::new(page, &self.station));
        self.settings_anchor = anchor;
        self.settings_focused = false;
        self.startup = startup::is_on();
        app.open_window(settings_window(), settings_options(&self.look));
        self.send(&Command::SettingsOpened);
    }

    /// Sends what is still typed and forgets the closed window.
    fn settings_closed(&mut self) {
        if let Some(command) = self
            .settings
            .take()
            .and_then(|settings| settings.close(&self.station))
        {
            self.send(&command);
        }
    }

    fn toggle_popup(&mut self, app: &mut AppControl<'_>, point: Point, trigger: Trigger) {
        let Some(native) = &self.native else {
            return;
        };
        let anchor = Anchor {
            icon: native.icon.rect(),
            point: Some(point),
            cursor: cursor(),
        };
        let visible = app.is_window_visible(popup_window());
        match self
            .popup
            .activate(visible, anchor, trigger, Instant::now())
        {
            PopupToggleAction::RemainShown => native.window.claim_foreground(),
            PopupToggleAction::Show => {
                native.window.claim_foreground();
                native.send(&Command::Refresh);
                if app.windows().contains(&popup_window()) {
                    app.show_window(popup_window());
                } else {
                    app.open_window(popup_window(), popup_options(&self.look));
                }
            }
            PopupToggleAction::Hide => app.hide_window(popup_window()),
            PopupToggleAction::RemainHidden => {}
        }
    }

    fn activate(&mut self, app: &mut AppControl<'_>, activation: Activation) {
        match activation {
            Activation::OpenSettings => self.open_settings(app, Page::Overview, None),
            Activation::OpenDiagnostics => self.open_settings(app, Page::General, None),
            Activation::Exit => self.exit(app),
            Activation::Tray => {}
            _ if self.station.state.is_none() => self.waiting.push(activation),
            Activation::EnterPlay => self.send(&Command::EnterPlay),
            Activation::EnterDesktop => self.send(&Command::EnterDesktop),
            Activation::ToggleAutomatic => self.send(&Command::ToggleAutomatic),
            Activation::SignIn => {
                if self
                    .station
                    .state
                    .as_ref()
                    .is_some_and(|state| !state.start_minimized)
                {
                    self.open_settings(app, Page::Overview, None);
                }
            }
        }
    }

    fn native_event(&mut self, app: &mut AppControl<'_>, event: NativeEvent) {
        match event {
            NativeEvent::Icon(point, trigger) => self.toggle_popup(app, point, trigger),
            NativeEvent::Launch(activation) => self.activate(app, activation),
            NativeEvent::Exit => self.exit(app),
            NativeEvent::TaskbarCreated => {
                if let Some(native) = &mut self.native {
                    native.icon.restore();
                }
            }
            NativeEvent::SettingsChanged => {
                let look = system_look();
                if look != self.look {
                    self.look = look;
                    self.look_revision += 1;
                    // The next turn draws the windows, and each applies it.
                    app.waker().wake();
                }
            }
            NativeEvent::DisplaysChanged => {
                if let Some(native) = &mut self.native {
                    native.icon.refresh();
                }
                let shown = |window| app.is_window_visible(window);
                if shown(popup_window()) || shown(settings_window()) {
                    self.send(&Command::Refresh);
                }
            }
        }
    }

    fn engine_event(&mut self, app: &AppControl<'_>, event: EngineEvent) {
        let failed = |station: &Station| {
            let notice = station.state.as_ref()?.notice.as_ref()?;
            (!notice.ok).then(|| (notice.id, notice.text.clone()))
        };
        let before = failed(&self.station);
        let started = self.station.state.is_none() || self.station.down.is_some();
        let trouble = match event {
            EngineEvent::State(state) => {
                let trouble = self.station.update(*state);
                // What Settings asked for as it opened was lost.
                if started && self.settings.is_some() {
                    self.send(&Command::SettingsOpened);
                }
                trouble
            }
            EngineEvent::Down(reason) => self.station.engine_down(reason),
        };
        let Some(native) = &mut self.native else {
            return;
        };
        native
            .icon
            .show(self.station.image(), &self.station.tooltip());
        // An open window already shows it.
        let settings =
            app.is_window_visible(settings_window()) && !app.is_window_minimized(settings_window());
        if let Some(trouble) = trouble
            && !settings
            && !app.is_window_visible(popup_window())
        {
            native.notify(&trouble);
        }
        // Only Settings shows the outcome of a command.
        if let Some(notice) = failed(&self.station).filter(|notice| Some(notice) != before.as_ref())
            && self.settings.is_none()
        {
            native.notify(&Trouble {
                title: APP_TITLE,
                text: notice.1,
            });
        }
    }

    fn act(&mut self, app: &mut AppControl<'_>, action: Action) {
        match action {
            Action::Send(command) => self.send(&command),
            Action::OpenSettings(page) => {
                let anchor = self.settings_anchor.take();
                self.open_settings(app, page, anchor);
            }
            Action::CloseSettings => {
                self.settings_closed();
                app.close_window(settings_window());
            }
            Action::SetStartup(on) => {
                if let Err(error) = startup::set(on)
                    && let Some(native) = &self.native
                {
                    native.notify(&Trouble {
                        title: "Start with Windows wasn't changed",
                        text: error.to_string(),
                    });
                }
                self.startup = startup::is_on();
            }
            Action::OpenWindowsSettings(address) => shell::open(address),
            Action::Exit => self.exit(app),
        }
    }

    fn draw_popup(&mut self, ui: &mut Ui<'_>) {
        let anchor = self.popup.anchor();
        let action = self.popup.ui(
            ui,
            window_handle(ui),
            &self.look,
            Instant::now(),
            &self.station,
        );
        if matches!(action, Some(Action::OpenSettings(_))) {
            self.settings_anchor = anchor;
        }
        self.actions.extend(action);
    }

    fn draw_settings(&mut self, ui: &mut Ui<'_>) {
        let Some(settings) = &mut self.settings else {
            return;
        };
        // The first frame, before the window shows.
        if !self.applied.contains_key(&settings_window())
            && let Some(window) = window_handle(ui)
        {
            icon::show_app_icon(window);
            place_settings(window, self.settings_anchor.take().as_ref());
        }
        self.actions
            .extend(settings.ui(ui, &self.look, &self.station, self.startup));
        // What changed outside while another window had the focus.
        let focused = ui.window_focused();
        if focused && !std::mem::replace(&mut self.settings_focused, focused) {
            self.startup = startup::is_on();
            self.send(&Command::Refresh);
        }
        self.settings_focused = focused;
    }
}

impl App for TrayApp {
    fn ui(&mut self, ui: &mut Ui<'_>) {
        let window = ui.window();
        if window == popup_window() {
            self.draw_popup(ui);
        } else if window == settings_window() {
            self.draw_settings(ui);
        }
        // A new window has the current look from its options.
        let applied = self.applied.entry(window).or_insert(self.look_revision);
        if *applied != self.look_revision {
            *applied = self.look_revision;
            let (light, dark) = self.look.themes();
            ui.set_themes(light, dark);
        }
        if !self.actions.is_empty() {
            ui.waker().wake();
        }
    }

    fn close_requested(&mut self, window: Window) -> bool {
        if window != settings_window() {
            return true;
        }
        if self
            .settings
            .as_mut()
            .is_some_and(|settings| !settings.may_close())
        {
            return false;
        }
        self.settings_closed();
        true
    }

    // Never quits for having no window open; only Exit does.
    fn update(&mut self, app: &mut AppControl<'_>) {
        // First: a window opened below counts as open only after this returns.
        if !app.windows().contains(&settings_window()) {
            self.settings_closed();
            self.applied.remove(&settings_window());
        }
        if self.native.is_none() {
            match Native::start(&app.waker()) {
                Ok(native) => self.native = Some(native),
                Err(error) => {
                    *self.failure.borrow_mut() = Some(error);
                    return app.quit();
                }
            }
            // Settings opens before the engine has answered.
            for activation in std::mem::take(&mut self.waiting) {
                self.activate(app, activation);
            }
        }
        // A busy shell, as at sign-in, may have refused the icon.
        if let Some(native) = &mut self.native {
            native.icon.ensure_present();
        }
        while let Some(event) = self
            .native
            .as_ref()
            .and_then(|native| native.engine.next_event())
        {
            self.engine_event(app, event);
        }
        if self.station.state.is_some() {
            for activation in std::mem::take(&mut self.waiting) {
                self.activate(app, activation);
            }
        }
        while let Some(event) = self.native.as_ref().and_then(|native| native.events.pop()) {
            self.native_event(app, event);
        }
        for action in std::mem::take(&mut self.actions) {
            self.act(app, action);
        }
    }
}

/// The Windows 11 look with the system accent.
fn system_look() -> Look {
    let accent = appearance::accent().map_or(Accent::WINDOWS_DEFAULT, |shades| {
        Accent::rgb(shades.light, shades.dark)
    });
    Look::windows_11(accent)
}

/// Centres a new Settings window in the work area of the icon's monitor, or
/// else the primary one, before it first shows. It moves onto that monitor
/// first, so its size is known at that monitor's scale.
fn place_settings(window: isize, anchor: Option<&Anchor>) {
    let Some(screen) = placement::settings_screen(anchor, &NativePopup::screens()) else {
        return;
    };
    let work = screen.work_area;
    NativePopup::move_to(
        window,
        Point {
            x: work.left,
            y: work.top,
        },
    );
    let Some(frame) = NativePopup::frame(window) else {
        return;
    };
    let rect = placement::centered(work, frame.rect.size());
    NativePopup::set_rect(window, rect);
    // Windows keeps the window at its minimum size where the work area is
    // smaller, so it is centred again at the size it really has.
    if let Some(frame) = NativePopup::frame(window)
        && frame.rect.size() != rect.size()
    {
        NativePopup::move_to(window, placement::centered_origin(work, frame.rect.size()));
    }
}

/// The raw handle of the window being drawn.
fn window_handle(ui: &Ui<'_>) -> Option<isize> {
    match ui.window_handle().ok()?.as_raw() {
        RawWindowHandle::Win32(handle) => Some(handle.hwnd.get()),
        _ => None,
    }
}
