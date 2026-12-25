//! The Settings window: a list of pages and the chosen one. Every change is
//! sent to the engine at once, and what shows is what the engine reports back.

mod general;
mod overview;
mod screen;
mod sound;
mod tv;

use super::{Action, components, popup, theme::Look};
use crate::{
    protocol::{Command, State, Step},
    station::Station,
};
use cpui::{IconName, Ui};

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Hash)]
pub enum Page {
    #[default]
    Overview,
    Screen,
    Sound,
    Tv,
    General,
}

impl Page {
    pub const ALL: [Self; 5] = [
        Self::Overview,
        Self::Screen,
        Self::Sound,
        Self::Tv,
        Self::General,
    ];

    #[must_use]
    pub fn title(self) -> &'static str {
        match self {
            Self::Overview => "Overview",
            Self::Screen => "Play screen",
            Self::Sound => "Sound",
            Self::Tv => "TV control",
            Self::General => "General",
        }
    }

    fn icon(self) -> IconName {
        match self {
            Self::Overview => IconName::Home,
            Self::Screen => IconName::Monitor,
            Self::Sound => IconName::VolumeHigh,
            Self::Tv => IconName::Zap,
            Self::General => IconName::Settings,
        }
    }

    /// The page where a setup step is done.
    fn of(step: Step) -> Self {
        match step {
            Step::Screen => Self::Screen,
            Step::Connection | Step::Remote | Step::Power | Step::Input => Self::Tv,
        }
    }

    fn needs_setup(self, state: &State) -> bool {
        self != Self::Overview
            && state
                .setup
                .iter()
                .any(|step| !step.done && Self::of(step.step) == self)
    }
}

const UNSTORED_TOKEN: &str = "unstored token";

/// The window while it is open: the page and what is typed but not yet sent.
#[derive(Debug, Default)]
pub struct Settings {
    pub page: Page,
    tv: tv::Drafts,
    /// The newest notice when the window opened, or shown since.
    notice: Option<u32>,
    /// The window was asked to close over a token that is not stored.
    ask_token: bool,
    /// The waiting import was asked about.
    asked_import: bool,
}

/// What a page draws from and where its actions go.
struct Context<'c> {
    look: &'c Look,
    state: &'c State,
    /// Whether the engine takes commands now.
    running: bool,
    actions: &'c mut Vec<Action>,
}

impl Context<'_> {
    fn send(&mut self, command: Command) {
        self.actions.push(Action::Send(command));
    }
}

impl Settings {
    #[must_use]
    pub fn new(page: Page, station: &Station) -> Self {
        Self {
            page,
            notice: newest_notice(station),
            ..Self::default()
        }
    }

    /// Whether the window may close now; if not, it asks about the token.
    pub fn may_close(&mut self) -> bool {
        self.ask_token = self.tv.has_token();
        !self.ask_token
    }

    /// Sends what is typed as the window closes.
    #[must_use]
    pub fn close(self, station: &Station) -> Option<Command> {
        self.tv.connection_change(station.state.as_ref()?)
    }

    /// Draws Settings filling its window. `startup` is whether SteamStation
    /// starts with Windows.
    pub fn ui(
        &mut self,
        ui: &mut Ui<'_>,
        look: &Look,
        station: &Station,
        startup: bool,
    ) -> Vec<Action> {
        let mut actions = Vec::new();
        self.show_notice(ui, station);
        let page = self.page;
        ui.row().fill().items_stretch().children(|ui| {
            self.pages(ui, look, station);
            // Each page keeps its own scroll position.
            ui.key(page, |ui| {
                ui.scroll().w_fill().h_fill().children(|ui| {
                    ui.column()
                        .w_fill()
                        .px(look.space.xl)
                        .pt(look.space.l)
                        .pb(look.space.xl)
                        .gap(look.space.s)
                        .children(|ui| {
                            ui.text(page.title())
                                .text_size(look.text.title)
                                .font_semibold();
                            components::trouble(ui, look, station);
                            if let Some(state) = &station.state {
                                let mut context = Context {
                                    look,
                                    state,
                                    running: station.down.is_none(),
                                    actions: &mut actions,
                                };
                                match page {
                                    Page::Overview => {
                                        overview::show(ui, &mut context, &mut self.page)
                                    }
                                    Page::Screen => screen::show(ui, &mut context),
                                    Page::Sound => sound::show(ui, &mut context),
                                    Page::Tv => tv::show(ui, &mut context, &mut self.tv),
                                    Page::General => general::show(
                                        ui,
                                        &mut context,
                                        startup,
                                        &mut self.asked_import,
                                    ),
                                }
                            } else if station.down.is_none() {
                                popup::starting(ui, look);
                            }
                        });
                });
            });
        });
        self.ask_about_token(ui, &mut actions);
        actions
    }

    fn pages(&mut self, ui: &mut Ui<'_>, look: &Look, station: &Station) {
        let state = station.state.as_ref();
        ui.column()
            .w(look.sizes.sidebar)
            .h_fill()
            .p(look.space.s)
            .pt(look.space.l)
            .gap(look.space.lines)
            .children(|ui| {
                for page in Page::ALL {
                    let item = ui
                        .sidebar_item(&mut self.page, page, page.title())
                        .icon(page.icon());
                    if state.is_some_and(|state| page.needs_setup(state)) {
                        item.badge("Set up");
                    }
                }
            });
    }

    fn show_notice(&mut self, ui: &mut Ui<'_>, station: &Station) {
        let newest = newest_notice(station);
        if newest == self.notice {
            return;
        }
        self.notice = newest;
        if let Some(notice) = station
            .state
            .as_ref()
            .and_then(|state| state.notice.as_ref())
        {
            let toast = ui.toast(&notice.text);
            if notice.ok {
                toast.success()
            } else {
                toast.danger()
            };
        }
    }

    fn ask_about_token(&mut self, ui: &mut Ui<'_>, actions: &mut Vec<Action>) {
        if std::mem::take(&mut self.ask_token) {
            self.page = Page::Tv;
            ui.open_dialog(UNSTORED_TOKEN);
        }
        let discard = ui
            .alert_dialog(UNSTORED_TOKEN, "Close without storing the access token?")
            .description("The token you entered is not stored yet.")
            .cancel("Keep editing")
            .confirm("Discard")
            .danger()
            .confirmed();
        if discard {
            self.tv.discard_token();
            actions.push(Action::CloseSettings);
        }
    }
}

fn newest_notice(station: &Station) -> Option<u32> {
    Some(station.state.as_ref()?.notice.as_ref()?.id)
}
