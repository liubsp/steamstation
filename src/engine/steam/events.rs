//! Windows' notices about windows of all programs.

use crate::engine::blocking::Result;
use std::{
    cell::OnceCell,
    sync::{Arc, mpsc},
    thread::{self, JoinHandle},
};
use tokio::sync::Notify;
use windows::{
    Win32::{
        Foundation::{HWND, LPARAM, WPARAM},
        System::Threading::GetCurrentThreadId,
        UI::{
            Accessibility::{HWINEVENTHOOK, SetWinEventHook, UnhookWinEvent},
            WindowsAndMessaging::{
                CHILDID_SELF, EVENT_OBJECT_CREATE, EVENT_OBJECT_DESTROY, EVENT_OBJECT_HIDE,
                EVENT_OBJECT_NAMECHANGE, GA_ROOT, GetAncestor, GetMessageW, MSG, OBJID_WINDOW,
                PM_NOREMOVE, PeekMessageW, PostThreadMessageW, WINEVENT_OUTOFCONTEXT, WM_QUIT,
            },
        },
    },
    core::Error,
};

thread_local! {
    /// Whom the hooks of this thread notify.
    static CHANGED: OnceCell<Arc<Notify>> = const { OnceCell::new() };
}

/// Hooks on a thread of their own: Windows calls them from the message loop of
/// the thread that set them, and only that thread can remove them.
pub struct WindowEvents {
    thread: Option<JoinHandle<()>>,
    thread_id: u32,
}

impl WindowEvents {
    pub fn subscribe(changed: Arc<Notify>) -> Result<Self> {
        let (ready, started) = mpsc::channel();
        let thread = thread::Builder::new()
            .name("Steam window events".to_owned())
            .spawn(move || listen(changed, &ready))
            .map_err(|error| error.to_string())?;
        let thread_id = started
            .recv()
            .map_err(|_| "The thread for window events ended unexpectedly.")??;
        Ok(Self {
            thread: Some(thread),
            thread_id,
        })
    }
}

impl Drop for WindowEvents {
    fn drop(&mut self) {
        // SAFETY: the id stays the thread's while its handle is open.
        let asked = unsafe { PostThreadMessageW(self.thread_id, WM_QUIT, WPARAM(0), LPARAM(0)) };
        // Left alone if it can't be asked to end.
        if let (Ok(()), Some(thread)) = (asked, self.thread.take()) {
            let _ = thread.join();
        }
    }
}

fn listen(changed: Arc<Notify>, ready: &mpsc::Sender<windows::core::Result<u32>>) {
    // The thread is new, so nothing is set yet.
    let _ = CHANGED.with(|cell| cell.set(changed));
    let mut message = MSG::default();
    // SAFETY: `message` is this thread's. The look gives the thread its message
    // queue, before anybody can send it the end.
    let _ = unsafe { PeekMessageW(&mut message, None, 0, 0, PM_NOREMOVE) };
    let hooks = Hooks::set();
    // SAFETY: takes nothing.
    let _ = ready.send(
        hooks
            .as_ref()
            .map(|_| unsafe { GetCurrentThreadId() })
            .map_err(Clone::clone),
    );
    if hooks.is_ok() {
        // SAFETY: as above. Zero is the end, less is an error.
        while unsafe { GetMessageW(&mut message, None, 0, 0) }.0 > 0 {}
    }
}

struct Hooks(Vec<HWINEVENTHOOK>);

impl Hooks {
    fn set() -> windows::core::Result<Self> {
        let mut hooks = Self(Vec::new());
        for (first, last) in [
            // Created, destroyed, shown and hidden.
            (EVENT_OBJECT_CREATE, EVENT_OBJECT_HIDE),
            (EVENT_OBJECT_NAMECHANGE, EVENT_OBJECT_NAMECHANGE),
        ] {
            // SAFETY: a hook out of context needs no module, and the function
            // is always there.
            let hook = unsafe {
                SetWinEventHook(
                    first,
                    last,
                    None,
                    Some(on_event),
                    0,
                    0,
                    WINEVENT_OUTOFCONTEXT,
                )
            };
            if hook.is_invalid() {
                return Err(Error::from_thread());
            }
            hooks.0.push(hook);
        }
        Ok(hooks)
    }
}

impl Drop for Hooks {
    fn drop(&mut self) {
        for hook in &self.0 {
            // SAFETY: set on this thread and removed once. Should it fail, the
            // hook goes with the thread.
            let _ = unsafe { UnhookWinEvent(*hook) };
        }
    }
}

unsafe extern "system" fn on_event(
    _: HWINEVENTHOOK,
    event: u32,
    window: HWND,
    object: i32,
    child: i32,
    _: u32,
    _: u32,
) {
    // SAFETY: any handle may be asked about, also one that is gone.
    let root = |window| unsafe { GetAncestor(window, GA_ROOT) };
    if concerns_a_window(event, window, object, child, root) {
        CHANGED.with(|changed| {
            if let Some(changed) = changed.get() {
                changed.notify_one();
            }
        });
    }
}

/// Whether an event is about a whole window, not about something inside one.
fn concerns_a_window(
    event: u32,
    window: HWND,
    object: i32,
    child: i32,
    root: impl FnOnce(HWND) -> HWND,
) -> bool {
    if window.is_invalid() || object != OBJID_WINDOW.0 || child != CHILDID_SELF.cast_signed() {
        return false;
    }
    let root = root(window);
    // A destroyed window may have no ancestors any more.
    root == window || (event == EVENT_OBJECT_DESTROY && root.is_invalid())
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::{ffi::c_void, time::Duration};
    use tokio::time::timeout;
    use windows::{
        Win32::UI::WindowsAndMessaging::{
            CreateWindowExW, DestroyWindow, EVENT_OBJECT_SHOW, OBJID_CLIENT, WINDOW_EX_STYLE,
            WINDOW_STYLE,
        },
        core::w,
    };

    fn window(number: usize) -> HWND {
        HWND(number as *mut c_void)
    }

    #[test]
    fn only_whole_windows_count_also_when_they_are_gone() {
        let concerns =
            |event, root| concerns_a_window(event, window(1), OBJID_WINDOW.0, 0, |_| window(root));
        for event in [
            EVENT_OBJECT_SHOW,
            EVENT_OBJECT_HIDE,
            EVENT_OBJECT_NAMECHANGE,
        ] {
            assert!(concerns(event, 1));
            assert!(!concerns(event, 2), "a window inside another");
            assert!(!concerns(event, 0));
        }
        assert!(concerns(EVENT_OBJECT_DESTROY, 0));
        assert!(!concerns(EVENT_OBJECT_DESTROY, 2));
    }

    #[test]
    fn the_many_events_inside_windows_ask_windows_nothing() {
        let concerns = |handle, object, child| {
            concerns_a_window(EVENT_OBJECT_SHOW, window(handle), object, child, |_| {
                panic!("asked")
            })
        };
        assert!(!concerns(1, OBJID_CLIENT.0, 0));
        assert!(!concerns(1, OBJID_WINDOW.0, 2));
        assert!(!concerns(0, OBJID_WINDOW.0, 0));
    }

    #[tokio::test]
    async fn a_new_window_is_noticed() {
        let changed = Arc::<Notify>::default();
        let events = WindowEvents::subscribe(Arc::clone(&changed)).expect("the hooks");
        // Never shown.
        let own = unsafe {
            CreateWindowExW(
                WINDOW_EX_STYLE(0),
                w!("STATIC"),
                w!("SteamStation test"),
                WINDOW_STYLE(0),
                0,
                0,
                0,
                0,
                None,
                None,
                None,
                None,
            )
        }
        .expect("a window");
        let noticed = timeout(Duration::from_secs(10), changed.notified()).await;
        unsafe { DestroyWindow(own) }.expect("the window is this thread's");
        assert!(noticed.is_ok());
        drop(events);
        assert_eq!(Arc::strong_count(&changed), 1, "the thread still runs");
    }
}
