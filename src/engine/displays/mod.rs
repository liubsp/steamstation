//! Switches the PC between its desktop screens and the play screen.

mod layout;
mod native;

use super::{
    blocking::{self, Caller, Error, Exclusive, Result},
    log::Log,
    settings::DisplayQuality,
};
use crate::protocol::{Mode, Pins};
use layout::{Found, Goal, Remembered};
use native::Layout;
use std::{future::Future, sync::Arc, time::Duration};

/// How often Windows is asked whether a change has happened.
const LOOKS: u32 = 20;
const HALF_SECOND: Duration = Duration::from_millis(500);
const QUARTER_SECOND: Duration = Duration::from_millis(250);

/// A connected screen.
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Screen {
    /// The same after a restart and on another day.
    pub id: String,
    pub name: String,
    /// Whether the desktop extends to it.
    pub active: bool,
    /// What it offers, known only while it is active.
    pub modes: Vec<DisplayQuality>,
    pub current: Option<DisplayQuality>,
    pub hdr_supported: bool,
}

pub trait Displays {
    fn list(&self) -> impl Future<Output = Result<Vec<Screen>>>;

    /// Leaves only the play screen on, or every connected screen but that one,
    /// each with the picture it had when it was last on.
    fn switch(&self, to: Mode, play_screen: &str) -> impl Future<Output = Result<()>>;

    /// Turns `screen` on beside those that are on.
    fn enable(&self, screen: &str) -> impl Future<Output = Result<()>>;

    /// Gives `screen` the pinned picture, and returns the one it has then.
    fn apply_pins(&self, screen: &str, pins: Pins) -> impl Future<Output = Result<DisplayQuality>>;

    /// Moves the pointer to the corner of the only screen that is on.
    fn park_pointer(&self) -> impl Future<Output = Result<()>>;

    /// Waits until a change that was given up has ended, so that a time limit
    /// for the next one covers only that.
    fn idle(&self) -> impl Future<Output = ()>;
}

/// The screens of this PC. One change runs at a time: one that was given up
/// ends before the next begins.
pub struct WindowsDisplays {
    changes: Exclusive<Remembered>,
}

impl WindowsDisplays {
    /// The log gets what goes wrong in a change that was given up.
    #[must_use]
    pub fn new(log: Arc<Log>) -> Self {
        Self {
            changes: Exclusive::new(log),
        }
    }
}

impl Displays for WindowsDisplays {
    /// Doesn't wait for a running switch, so that Settings can open during one.
    async fn list(&self) -> Result<Vec<Screen>> {
        blocking::run(|| {
            let layout = Layout::read()?;
            let connected = layout.screens.into_iter().filter(|found| found.connected);
            Ok(connected.map(|found| found.screen).collect())
        })
        .await
    }

    async fn switch(&self, to: Mode, play_screen: &str) -> Result<()> {
        let play_screen = play_screen.to_owned();
        self.changes
            .run(move |remembered, caller| switch(remembered, caller, to, &play_screen))
            .await
    }

    async fn enable(&self, screen: &str) -> Result<()> {
        let screen = screen.to_owned();
        self.changes
            .run(move |_, caller| enable(caller, &screen))
            .await
    }

    async fn apply_pins(&self, screen: &str, pins: Pins) -> Result<DisplayQuality> {
        let screen = screen.to_owned();
        self.changes
            .run(move |_, caller| apply_pins(caller, &screen, pins))
            .await
    }

    async fn park_pointer(&self) -> Result<()> {
        self.changes
            .run(|_, _| {
                let (x, y) = layout::corner(&Layout::read()?.screens)?;
                native::move_pointer(x, y)
            })
            .await
    }

    async fn idle(&self) {
        self.changes.idle().await;
    }
}

fn switch(remembered: &mut Remembered, caller: &Caller, to: Mode, play_screen: &str) -> Result<()> {
    let mut before = Layout::read()?;
    remembered.observe(&before.screens);
    let wanted = layout::wanted(&before.screens, to, play_screen)?;
    layout::enable(&mut before.paths, &wanted)?;
    native::apply(&before.paths, &before.modes)
        .map_err(|error| Error::windows("Windows display switching failed.", error))?;
    remembered.switched();
    let settled = wait_for(caller, HALF_SECOND, |screens| {
        layout::are_on(&screens, &wanted).then_some(screens)
    })?
    .ok_or(
        "Windows did not settle on the requested display layout. Press Win+P to recover manually.",
    )?;
    remembered.give_back(&settled, |remembered, found, goal| {
        restore(remembered, caller, found, goal)
    })
}

/// Gives a screen back the picture it had when it was last on.
fn restore(remembered: &Remembered, caller: &Caller, found: &Found, goal: Goal) -> Result<()> {
    change(
        found,
        goal,
        "The previous display mode could not be restored.",
    )?;
    wait_for(caller, QUARTER_SECOND, |screens| {
        let screen = &layout::active(&screens, &found.screen.id)?.screen;
        remembered.is_restored(screen).then_some(())
    })?
    .ok_or_else(|| {
        "The previous display quality could not be restored after switching screens.".into()
    })
}

fn enable(caller: &Caller, screen: &str) -> Result<()> {
    let mut before = Layout::read()?;
    let wanted = layout::wanted_beside(&before.screens, screen)?;
    layout::enable(&mut before.paths, &wanted)?;
    native::apply(&before.paths, &before.modes).map_err(|error| {
        Error::windows(
            "The Play screen could not be enabled alongside the active screens.",
            error,
        )
    })?;
    wait_for(caller, QUARTER_SECOND, |screens| {
        layout::are_on(&screens, &wanted).then_some(())
    })?
    .ok_or_else(|| "The Play screen did not become active alongside the existing screens.".into())
}

fn apply_pins(caller: &Caller, screen: &str, pins: Pins) -> Result<DisplayQuality> {
    let screens = Layout::read()?.screens;
    let (found, current) = layout::active(&screens, screen)
        .and_then(|found| Some((found, found.screen.current?)))
        .ok_or("The calibrated play screen is not active.")?;
    if pins == Pins::default() {
        return Ok(current);
    }
    let goal = Goal::pinned(&found.screen, current, pins)?;
    change(
        found,
        goal,
        "The pinned play-screen mode could not be applied.",
    )?;
    wait_for(caller, HALF_SECOND, |screens| {
        let screen = &layout::active(&screens, screen)?.screen;
        screen.current.filter(|_| goal.is_met_by(screen))
    })?
    .ok_or_else(|| "The play screen did not settle at its pinned settings.".into())
}

/// Asks Windows for the picture; it has it some time later.
fn change(found: &Found, goal: Goal, refused: &'static str) -> Result<()> {
    let Some(current) = found.screen.current else {
        return Ok(());
    };
    if goal.needs_mode(current) {
        native::set_mode(found, goal).map_err(|error| Error::windows(refused, error))?;
    }
    if found.screen.hdr_supported
        && let Some(on) = goal.hdr
        && on != current.hdr
    {
        native::set_hdr(found, on).map_err(|error| {
            Error::windows("HDR could not be enabled on the play screen.", error)
        })?;
    }
    Ok(())
}

/// Looks at the screens until `look` finds what it looks for. `None` when the
/// time is up.
fn wait_for<T>(
    caller: &Caller,
    interval: Duration,
    look: impl Fn(Vec<Found>) -> Option<T>,
) -> Result<Option<T>> {
    for _ in 0..LOOKS {
        caller.check()?;
        if let Some(found) = look(Layout::read()?.screens) {
            return Ok(Some(found));
        }
        caller.pause(interval)?;
    }
    Ok(None)
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::engine::storage::DataFolder;

    /// Only reads.
    #[tokio::test]
    async fn the_screens_of_this_pc_have_an_id_and_offer_modes() {
        let folder = tempfile::tempdir().expect("a folder");
        let log = Log::new(&DataFolder::new(folder.path()));
        let displays = WindowsDisplays::new(Arc::new(log));
        let screens = displays.list().await.expect("a list");
        assert!(screens.iter().any(|screen| screen.active));
        for screen in screens {
            assert!(!screen.id.trim().is_empty());
            assert_eq!(screen.active, screen.current.is_some());
            assert_eq!(screen.active, !screen.modes.is_empty());
        }
    }
}
