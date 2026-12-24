//! Platform-neutral tray-activation rules for the popup.

use std::time::{Duration, Instant};

/// What activated the tray icon.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub enum Trigger {
    /// A click or a right click.
    #[default]
    Click,
    /// Enter or Space on the focused icon.
    Keyboard,
    /// The second click of a double click.
    DoubleClick,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum PopupToggleAction {
    Show,
    Hide,
    RemainHidden,
    RemainShown,
}

/// What an activation by `trigger` does to the popup.
///
/// A click toggles: it hides a visible popup and shows a hidden one, except
/// right after the popup lost the focus, since that click's own press took
/// the focus away; so a click on the icon closes an open popup.
///
/// A double click always leaves the popup shown. Its first click shows the
/// popup and its second press takes the focus away and hides it, so the
/// double click shows it again. A popup that is still visible stays shown,
/// even when the second press has already taken its focus.
#[must_use]
pub fn popup_toggle_action(
    visible: bool,
    recently_deactivated: bool,
    trigger: Trigger,
) -> PopupToggleAction {
    match (visible, trigger) {
        (true, Trigger::DoubleClick) => PopupToggleAction::RemainShown,
        (true, _) => PopupToggleAction::Hide,
        (false, Trigger::DoubleClick) => PopupToggleAction::Show,
        (false, _) if recently_deactivated => PopupToggleAction::RemainHidden,
        (false, _) => PopupToggleAction::Show,
    }
}

/// Remembers when the popup lost activation, so the tray click that caused it
/// does not immediately reopen the popup.
#[derive(Clone, Copy, Debug)]
pub struct RecentDeactivation {
    window: Duration,
    last: Option<Instant>,
}

impl RecentDeactivation {
    /// Counts a deactivation as recent for `window`, the double-click time.
    #[must_use]
    pub fn new(window: Duration) -> Self {
        Self { window, last: None }
    }

    pub fn record(&mut self, at: Instant) {
        self.last = Some(at);
    }

    pub fn take(&mut self, now: Instant) -> bool {
        self.last
            .take()
            .is_some_and(|when| now.saturating_duration_since(when) <= self.window)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_click_on_the_icon_toggles_and_a_double_click_shows() {
        use PopupToggleAction::{Hide, RemainHidden, RemainShown, Show};
        let (double_click, start) = (Duration::from_millis(500), Instant::now());
        // The press of a click on the icon takes the focus from the popup and
        // so hides it, just before the click arrives.
        let after_press = |after: Duration, trigger| {
            let mut recent = RecentDeactivation::new(double_click);
            recent.record(start);
            popup_toggle_action(false, recent.take(start + after), trigger)
        };
        assert_eq!(popup_toggle_action(false, false, Trigger::Click), Show);
        assert_eq!(popup_toggle_action(true, false, Trigger::Click), Hide);
        assert_eq!(
            after_press(Duration::from_millis(80), Trigger::Click),
            RemainHidden
        );
        assert_eq!(
            after_press(Duration::from_millis(80), Trigger::DoubleClick),
            Show
        );
        assert_eq!(after_press(Duration::from_secs(5), Trigger::Click), Show);
        assert_eq!(
            popup_toggle_action(true, false, Trigger::DoubleClick),
            RemainShown
        );
    }
}
