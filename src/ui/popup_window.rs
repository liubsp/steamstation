//! The popup window's behavior: what a tray activation does, dismissal,
//! placement beside the icon, and focus.

use super::{
    Action,
    placement::{self, Anchor, Target},
    popup,
    theme::Look,
};
use crate::{
    geometry::{Point, WindowFrame},
    popup_policy::{PopupToggleAction, RecentDeactivation, Trigger, popup_toggle_action},
    station::Station,
    windows::popup::NativePopup,
};
use cpui::{Key, Ui};
use std::time::{Duration, Instant};

/// Where the popup was last put, to tell when its size or scale changed.
#[derive(Clone, Copy, Debug)]
struct Placed {
    target: Target,
    size: (i32, i32),
    scale: f32,
}

pub struct PopupWindow {
    recent: RecentDeactivation,
    /// The anchor of the popup while it is shown.
    anchor: Option<Anchor>,
    placed: Option<Placed>,
    /// The window, once it has been made a tool window.
    window: Option<isize>,
    focused_once: bool,
    foreground_tried: bool,
    focus_first: bool,
}

impl PopupWindow {
    /// `double_click` is the system's double-click time.
    #[must_use]
    pub fn new(double_click: Duration) -> Self {
        Self {
            recent: RecentDeactivation::new(double_click),
            anchor: None,
            placed: None,
            window: None,
            focused_once: false,
            foreground_tried: false,
            focus_first: false,
        }
    }

    /// Decides what a tray activation does to the popup, `visible` or not.
    /// CPUI draws a window that is shown again before it shows it, so
    /// [`Self::ui`] places it.
    pub fn activate(
        &mut self,
        visible: bool,
        anchor: Anchor,
        trigger: Trigger,
        now: Instant,
    ) -> PopupToggleAction {
        let action = popup_toggle_action(visible, self.recent.take(now), trigger);
        match action {
            PopupToggleAction::Show => {
                self.reset();
                self.anchor = Some(anchor);
                self.focus_first = trigger == Trigger::Keyboard;
            }
            PopupToggleAction::Hide => self.reset(),
            // A double click's second press may have taken the focus before
            // the popup drew a frame to notice: it waits for the focus again
            // rather than hiding for that loss, and asks for it once.
            PopupToggleAction::RemainShown => {
                self.focused_once = false;
                self.foreground_tried = false;
            }
            PopupToggleAction::RemainHidden => {}
        }
        action
    }

    /// Where the popup is anchored while it is shown.
    #[must_use]
    pub fn anchor(&self) -> Option<Anchor> {
        self.anchor
    }

    /// Draws the popup and runs its window, identified by its raw `handle`
    /// when it has a native one, for one frame.
    pub fn ui(
        &mut self,
        ui: &mut Ui<'_>,
        handle: Option<isize>,
        look: &Look,
        now: Instant,
        station: &Station,
    ) -> Option<Action> {
        let focused = ui.window_focused();
        let mut hide = ui.key_pressed(Key::Escape);
        if focused {
            self.focused_once = true;
        } else if self.focused_once {
            self.recent.record(now);
            hide = true;
        }
        let output = popup::show(ui, look, station, &mut self.focus_first);
        // Opening Settings leaves the popup behind; a mode's progress shows in it.
        hide |= matches!(output.action, Some(Action::OpenSettings(_)));
        if hide {
            ui.hide_window();
            self.reset();
        } else {
            let resize = self.fit(ui, look, output.content_height);
            if let Some(window) = handle {
                self.run_native(ui, window, focused, resize, look);
            }
        }
        output.action
    }

    /// Forgets the shown popup's state, for a popup that hides or shows anew.
    fn reset(&mut self) {
        self.anchor = None;
        self.placed = None;
        self.focused_once = false;
        self.foreground_tried = false;
        self.focus_first = false;
    }

    /// Sizes the window to its content, up to the height of the work area,
    /// and returns the size it asked for, in logical pixels. Before the
    /// content has been laid out, it asks for a provisional size. CPUI holds a
    /// new window back for that first resizing frame only, so it shows with
    /// the next, drawn at the provisional size while it asks for the content's
    /// height: one frame may show stale before the height applies.
    fn fit(&self, ui: &mut Ui<'_>, look: &Look, content_height: f32) -> Option<(f32, f32)> {
        let max_height = self.placed.map_or(f32::INFINITY, |placed| {
            placed.target.max_height() as f32 / placed.scale
        });
        let height = if content_height > 0.0 {
            content_height.min(max_height).ceil()
        } else {
            1.0
        };
        let size = (look.sizes.popup_width, height);
        let (width, height) = ui.window_size();
        if (width - size.0).abs() <= 0.5 && (height - size.1).abs() <= 0.5 {
            return None;
        }
        ui.set_window_size(size.0, size.1);
        Some(size)
    }

    fn run_native(
        &mut self,
        ui: &mut Ui<'_>,
        window: isize,
        focused: bool,
        resize: Option<(f32, f32)>,
        look: &Look,
    ) {
        if self.window != Some(window) {
            NativePopup::prepare(window);
            self.window = Some(window);
        }
        if self.anchor.is_none() {
            return;
        }
        let Some(frame) = NativePopup::frame(window) else {
            return;
        };
        if resize.is_some()
            || self.placed.is_none_or(|placed| {
                placed.size != frame.rect.size() || placed.scale != frame.scale
            })
        {
            self.place(window, frame, resize, look);
        }
        if focused || self.focused_once || self.foreground_tried {
            return;
        }
        if frame.visible {
            // Once only: a popup that does not get the focus stays open until
            // Escape, the next activation, Settings, or Exit.
            NativePopup::foreground(window);
            self.foreground_tried = true;
        }
        // The first frames run before the window shows; one more follows.
        ui.request_repaint();
    }

    /// Puts the window beside the anchor, at the size `resize` asked for, in
    /// logical pixels, or else its own. The first time, it moves onto the
    /// target's monitor first, so its scale there is known.
    fn place(
        &mut self,
        window: isize,
        mut frame: WindowFrame,
        resize: Option<(f32, f32)>,
        look: &Look,
    ) {
        let Some(anchor) = self.anchor else {
            return;
        };
        let Some(target) =
            placement::target(&anchor, &NativePopup::screens(), look.sizes.popup_margin)
        else {
            return;
        };
        if self.placed.is_none() {
            let work = target.screen.work_area;
            NativePopup::move_to(
                window,
                Point {
                    x: work.left,
                    y: work.top,
                },
            );
            frame = NativePopup::frame(window).unwrap_or(frame);
        }
        // A requested size applies after the frame, so the window's own lags.
        let physical = |length: f32| (length * frame.scale).round() as i32;
        let size = resize.map_or(frame.rect.size(), |(width, height)| {
            (physical(width), physical(height))
        });
        NativePopup::move_to(window, target.position(size.0, size.1));
        self.placed = Some(Placed {
            target,
            size,
            scale: frame.scale,
        });
    }
}
