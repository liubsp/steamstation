//! Switches with Steam's Big Picture.

use super::{
    station::{Pc, Session, Station, caught},
    steam::{self, BigPictureWatch, CLOSE_BIG_PICTURE, OPEN_BIG_PICTURE, Steam},
    switching::Request,
};
use crate::protocol::Mode;
use std::{future::pending, rc::Rc, time::Duration};
use tokio::task::spawn_local;

/// How long after a switch by hand Big Picture may still open or close because
/// of it.
const ECHO: Duration = Duration::from_secs(5);

/// What Big Picture decides now.
#[derive(Clone, Copy, PartialEq, Eq)]
pub(super) enum Following {
    Nothing,
    /// Only when this Play mode ends.
    TheSession,
    Everything,
}

impl<P: Pc> Station<P> {
    pub fn update_following(&self) {
        let now = self.to_follow();
        self.following.send_if_modified(|following| {
            let modified = *following != now;
            *following = now;
            modified
        });
    }

    /// Starts over, so that Big Picture counts as closed only after it was open
    /// from now on.
    pub fn follow_again(&self) {
        self.following.send_replace(self.to_follow());
    }

    fn to_follow(&self) -> Following {
        if self.look(|view| view.settings.general.monitor_steam_automatically) {
            Following::Everything
        } else if self.session.get() == Some(Session::ByHand) {
            Following::TheSession
        } else {
            Following::Nothing
        }
    }

    pub async fn follow_steam(self: Rc<Self>) {
        let mut following = self.following.subscribe();
        loop {
            let now = *following.borrow_and_update();
            tokio::select! {
                biased;
                _ = following.changed() => {}
                () = self.follow(now) => {}
            }
        }
    }

    async fn follow(&self, what: Following) {
        let (work, reason) = match what {
            Following::Nothing => return pending().await,
            Following::TheSession => (
                caught(steam::until_closed(self.pc.steam())).await,
                "SteamStation lost track of this Play session. Use Desktop to return.",
            ),
            Following::Everything => (
                caught(self.follow_everything()).await,
                "SteamStation stopped following Steam. Restart it to try again.",
            ),
        };
        match work {
            Ok(Ok(())) => {
                self.log.info("SteamPlaySessionExitDetected", "");
                self.request(Request::following_steam(Mode::Desktop));
            }
            Ok(Err(error)) => self.fault("SteamMonitorFailed", &error.in_full(), reason),
            Err(panic) => self.fault("SteamMonitorFailed", &panic, reason),
        }
        // Until something else is to be followed.
        pending().await
    }

    async fn follow_everything(&self) -> super::blocking::Result<()> {
        let mut watch = BigPictureWatch::start(self.pc.steam(), false)?;
        loop {
            let (mode, message) = if watch.changed().await {
                (Mode::Play, "Steam Big Picture is open")
            } else {
                (Mode::Desktop, "Steam Big Picture is closed")
            };
            self.show(|view| message.clone_into(&mut view.message));
            let by_hand = self.by_hand.get().filter(|(_, ended)| {
                // Without an end it still runs.
                ended.is_none_or(|ended| ended.elapsed() < ECHO)
            });
            let ignored = match mode {
                // Steam may only now do what an earlier Play by hand asked for.
                Mode::Play => by_hand.is_some() || self.session.get().is_some(),
                Mode::Desktop => by_hand.is_some_and(|(last, _)| last == Mode::Desktop),
            };
            if !ignored {
                self.request(Request::following_steam(mode));
            }
        }
    }

    /// Switches because the user asked for it, which takes Steam along.
    pub fn switch_by_hand(self: &Rc<Self>, mode: Mode) {
        if self.look(|view| view.switching_to) == Some(mode) {
            return;
        }
        let address = match mode {
            Mode::Play => OPEN_BIG_PICTURE,
            Mode::Desktop => CLOSE_BIG_PICTURE,
        };
        let station = Rc::clone(self);
        let opening = spawn_local(async move {
            if let Err(error) = station.pc.steam().open(address).await {
                station.log.error("SteamLaunchFailed", &error.in_full());
            }
        });
        self.request(Request::by_hand(mode, opening));
    }
}
