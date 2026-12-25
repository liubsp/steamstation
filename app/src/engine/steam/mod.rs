//! Follows Steam's Big Picture, which is what Play mode is for.

mod big_picture;
mod events;

use super::blocking::{self, Com, Error, Result};
use events::WindowEvents;
use std::{future::Future, sync::Arc, time::Duration};
use tokio::{
    sync::Notify,
    time::{Instant, sleep, sleep_until, timeout, timeout_at},
};
use windows::{
    Win32::{
        System::Com::{COINIT_APARTMENTTHREADED, COINIT_DISABLE_OLE1DDE},
        UI::{
            Shell::{SEE_MASK_FLAG_NO_UI, SEE_MASK_NOASYNC, SHELLEXECUTEINFOW, ShellExecuteExW},
            WindowsAndMessaging::SW_SHOWNORMAL,
        },
    },
    core::{HSTRING, PCWSTR},
};

pub const OPEN_BIG_PICTURE: &str = "steam://open/bigpicture";
pub const CLOSE_BIG_PICTURE: &str = "steam://close/bigpicture";

/// How long Big Picture has to be open or closed before it counts: Steam
/// replaces its window now and then.
const STEADY: Duration = Duration::from_secs(2);
/// Looks also without an event, as one can be missed.
const RECONCILE: Duration = Duration::from_secs(5);
/// Events come in bursts, and looking at every window takes a moment.
const BETWEEN_LOOKS: Duration = Duration::from_millis(250);
const BRING_TO_FRONT: Duration = Duration::from_secs(15);

pub trait Steam {
    /// Ends when dropped.
    type Subscription;

    /// Whether Big Picture is open now.
    fn is_big_picture_open(&self) -> bool;

    /// Notifies `changed` when windows come, go or change their titles.
    fn subscribe(&self, changed: Arc<Notify>) -> Result<Self::Subscription>;

    /// Maximizes Big Picture in front of everything else, once it is there.
    /// False if that didn't work within 15 seconds.
    fn bring_to_front(&self) -> impl Future<Output = bool>;

    /// Opens a `steam://` address, which starts Steam if need be.
    fn open(&self, address: &'static str) -> impl Future<Output = Result<()>>;
}

/// The Steam of this PC.
pub struct WindowsSteam;

impl Steam for WindowsSteam {
    type Subscription = WindowEvents;

    fn is_big_picture_open(&self) -> bool {
        big_picture::is_open()
    }

    fn subscribe(&self, changed: Arc<Notify>) -> Result<WindowEvents> {
        WindowEvents::subscribe(changed)
    }

    async fn bring_to_front(&self) -> bool {
        repeat(big_picture::bring_to_front).await
    }

    async fn open(&self, address: &'static str) -> Result<()> {
        blocking::run(move || open(address)).await
    }
}

/// Tries until it works or the time is up. An attempt that hangs then, in a
/// call to a program that doesn't answer, is left to itself.
async fn repeat(bring_to_front: fn() -> bool) -> bool {
    let attempts = async {
        while !blocking::run(bring_to_front).await {
            sleep(BETWEEN_LOOKS).await;
        }
    };
    timeout(BRING_TO_FRONT, attempts).await.is_ok()
}

fn open(address: &str) -> Result<()> {
    // What the shell starts may need this kind of COM.
    let _com = Com::start(COINIT_APARTMENTTHREADED | COINIT_DISABLE_OLE1DDE)?;
    let file = HSTRING::from(address);
    let mut request = SHELLEXECUTEINFOW {
        cbSize: size_of::<SHELLEXECUTEINFOW>() as u32,
        // Waits until the address has been passed on, as this thread has no
        // message loop for the rest, and reports errors only here.
        fMask: SEE_MASK_NOASYNC | SEE_MASK_FLAG_NO_UI,
        lpFile: PCWSTR(file.as_ptr()),
        nShow: SW_SHOWNORMAL.0,
        ..Default::default()
    };
    // SAFETY: the request has its size, and its text outlives the call.
    unsafe { ShellExecuteExW(&mut request) }.map_err(Error::from)
}

/// Tells when Big Picture opens and closes for good.
pub struct BigPictureWatch<'a, S: Steam> {
    steam: &'a S,
    events: Arc<Notify>,
    _subscription: S::Subscription,
    open: bool,
    /// Since when it has been the other way.
    differs_since: Option<Instant>,
    /// When to look next: after an event, and without one.
    earliest: Instant,
    latest: Instant,
}

impl<'a, S: Steam> BigPictureWatch<'a, S> {
    /// Takes Big Picture as `open` until it has seen otherwise.
    pub fn start(steam: &'a S, open: bool) -> Result<Self> {
        let events = Arc::default();
        let now = Instant::now();
        Ok(Self {
            steam,
            _subscription: steam.subscribe(Arc::clone(&events))?,
            events,
            open,
            differs_since: None,
            earliest: now,
            latest: now,
        })
    }

    /// Waits for the next change, and returns whether Big Picture is open.
    /// Dropping the future loses nothing.
    pub async fn changed(&mut self) -> bool {
        loop {
            // Either an event or the time is a reason to look.
            let _ = timeout_at(self.latest, self.events.notified()).await;
            // Stands for the event, now used up, if the future is dropped here.
            self.latest = self.earliest;
            sleep_until(self.earliest).await;
            let open = self.steam.is_big_picture_open();
            let now = Instant::now();
            self.earliest = now + BETWEEN_LOOKS;
            self.latest = now + RECONCILE;
            if open == self.open {
                self.differs_since = None;
                continue;
            }
            let since = *self.differs_since.get_or_insert(now);
            if now - since >= STEADY {
                self.differs_since = None;
                self.open = open;
                return open;
            }
            self.latest = since + STEADY;
        }
    }
}

/// Waits until Big Picture is closed, once it has been open: Steam may take long
/// to start.
pub async fn until_closed(steam: &impl Steam) -> Result<()> {
    let mut watch = BigPictureWatch::start(steam, false)?;
    // The first change is that it is open.
    while watch.changed().await {}
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::{
        cell::{Cell, RefCell},
        future::pending,
        rc::Rc,
        thread,
    };
    use tokio::time::advance;

    #[derive(Default)]
    struct FakeSteam {
        open: Cell<bool>,
        looks: RefCell<Vec<Instant>>,
        events: RefCell<Arc<Notify>>,
        /// Held by each subscription.
        subscriptions: Rc<()>,
    }

    impl FakeSteam {
        fn set(&self, open: bool) {
            self.open.set(open);
            self.events.borrow().notify_one();
        }
    }

    impl Steam for FakeSteam {
        type Subscription = Rc<()>;

        fn is_big_picture_open(&self) -> bool {
            self.looks.borrow_mut().push(Instant::now());
            self.open.get()
        }

        fn subscribe(&self, changed: Arc<Notify>) -> Result<Rc<()>> {
            self.events.replace(changed);
            Ok(Rc::clone(&self.subscriptions))
        }

        fn bring_to_front(&self) -> impl Future<Output = bool> {
            pending()
        }

        fn open(&self, _: &'static str) -> impl Future<Output = Result<()>> {
            pending()
        }
    }

    const MOMENT: Duration = Duration::from_millis(300);

    #[tokio::test(start_paused = true)]
    async fn a_change_counts_once_it_has_lasted() {
        let steam = FakeSteam::default();
        steam.open.set(true);
        let mut watch = BigPictureWatch::start(&steam, false).expect("a watch");
        let started = Instant::now();
        assert!(watch.changed().await);
        assert_eq!(started.elapsed(), STEADY);

        steam.set(false);
        let closed = Instant::now();
        assert!(!watch.changed().await);
        assert!((STEADY..=STEADY + BETWEEN_LOOKS).contains(&closed.elapsed()));
    }

    #[tokio::test(start_paused = true)]
    async fn a_window_that_is_replaced_was_never_closed() {
        let steam = FakeSteam::default();
        steam.open.set(true);
        let mut watch = BigPictureWatch::start(&steam, true).expect("a watch");
        for _ in 0..10 {
            steam.set(false);
            assert!(timeout(STEADY - MOMENT, watch.changed()).await.is_err());
            steam.set(true);
            assert!(timeout(MOMENT, watch.changed()).await.is_err());
        }
    }

    #[tokio::test(start_paused = true)]
    async fn a_change_without_an_event_is_found_too() {
        let steam = FakeSteam::default();
        let mut watch = BigPictureWatch::start(&steam, false).expect("a watch");
        assert!(timeout(RECONCILE / 2, watch.changed()).await.is_err());
        steam.open.set(true);
        assert!(
            timeout(RECONCILE + STEADY, watch.changed())
                .await
                .expect("found in time")
        );
    }

    #[tokio::test(start_paused = true)]
    async fn an_event_noticed_by_a_dropped_wait_still_counts() {
        let steam = FakeSteam::default();
        let mut watch = BigPictureWatch::start(&steam, false).expect("a watch");
        assert!(timeout(BETWEEN_LOOKS / 4, watch.changed()).await.is_err());
        steam.set(true);
        // Too soon after the first look for another.
        assert!(timeout(BETWEEN_LOOKS / 4, watch.changed()).await.is_err());
        assert_eq!(steam.looks.borrow().len(), 1);
        let opened = timeout(STEADY + BETWEEN_LOOKS, watch.changed()).await;
        assert!(opened.expect("found in time"));
    }

    #[tokio::test(start_paused = true)]
    async fn an_attempt_that_hangs_is_not_waited_for() {
        let attempts = repeat(|| {
            thread::sleep(MOMENT);
            true
        });
        tokio::pin!(attempts);
        assert!(timeout(Duration::ZERO, &mut attempts).await.is_err());
        advance(BRING_TO_FRONT).await;
        assert!(!attempts.await);
        // One that answers is.
        assert!(repeat(|| true).await);
    }

    #[tokio::test(start_paused = true)]
    async fn a_flood_of_events_neither_hides_a_change_nor_means_a_flood_of_looks() {
        let steam = FakeSteam::default();
        let mut watch = BigPictureWatch::start(&steam, false).expect("a watch");
        let flood = async {
            loop {
                steam.set(true);
                sleep(Duration::from_millis(2)).await;
            }
        };
        tokio::select! {
            () = flood => unreachable!(),
            open = watch.changed() => assert!(open),
        }
        let looks = steam.looks.borrow();
        assert!(looks[0].elapsed() < STEADY + 2 * BETWEEN_LOOKS);
        assert!(
            looks
                .windows(2)
                .all(|pair| pair[1] - pair[0] >= BETWEEN_LOOKS)
        );
    }

    #[tokio::test(start_paused = true)]
    async fn waiting_for_the_end_of_a_session_listens_only_until_then() {
        let steam = FakeSteam::default();
        {
            let closed = until_closed(&steam);
            tokio::pin!(closed);
            // It is not open yet.
            assert!(timeout(RECONCILE * 3, &mut closed).await.is_err());
            steam.set(true);
            assert!(timeout(RECONCILE * 3, &mut closed).await.is_err());
            steam.set(false);
            closed.await.expect("a subscription");
            assert_eq!(Rc::strong_count(&steam.subscriptions), 1);
        }
        assert!(timeout(MOMENT, until_closed(&steam)).await.is_err());
        assert_eq!(Rc::strong_count(&steam.subscriptions), 1);
    }
}
