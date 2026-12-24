//! The app's hidden window. Its procedure turns the messages of the tray
//! icon, of Windows and of a second launch into queued plain events.

use super::{
    icon::{NIN_KEYSELECT, callback_point, decode_notify_callback},
    instance_suffix,
    popup::double_click_time,
    wide::nul_terminated,
};
use crate::{activation::Activation, geometry::Point, popup_policy::Trigger};
use std::{
    cell::RefCell,
    collections::VecDeque,
    rc::Rc,
    time::{Duration, Instant},
};
use windows::{
    Win32::{
        Foundation::{CloseHandle, HINSTANCE, HWND, LPARAM, LRESULT, WPARAM},
        System::{
            LibraryLoader::GetModuleHandleW,
            Threading::{OpenProcess, PROCESS_SYNCHRONIZE, WaitForSingleObject},
        },
        UI::{
            Shell::NIN_SELECT,
            WindowsAndMessaging::{
                AllowSetForegroundWindow, CREATESTRUCTW, ChangeWindowMessageFilterEx,
                CreateWindowExW, DefWindowProcW, DestroyWindow, FindWindowW, GWLP_USERDATA,
                GetWindowLongPtrW, GetWindowThreadProcessId, MB_ICONERROR, MB_OK, MSGFLT_ALLOW,
                MessageBoxW, PostMessageW, RegisterClassW, RegisterWindowMessageW,
                SetForegroundWindow, SetWindowLongPtrW, UnregisterClassW, WINDOW_EX_STYLE,
                WINDOW_STYLE, WM_APP, WM_CLOSE, WM_CONTEXTMENU, WM_DISPLAYCHANGE, WM_ENDSESSION,
                WM_LBUTTONDBLCLK, WM_NCCREATE, WM_SETTINGCHANGE, WNDCLASSW,
            },
        },
    },
    core::{Error, PCWSTR, Result, w},
};

pub const ICON_ID: u32 = 1;
pub const ICON_CALLBACK: u32 = WM_APP + 1;
const LAUNCH_MESSAGE: u32 = WM_APP + 2;
/// How long `--exit` waits for the running app to end.
/// Longer than the app waits for its engine.
const EXIT_TIMEOUT_MS: u32 = 30_000;

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum NativeEvent {
    /// The icon was used, at this point in physical pixels.
    Icon(Point, Trigger),
    /// The app was launched again.
    Launch(Activation),
    /// The taskbar was made anew and has lost the icon.
    TaskbarCreated,
    /// A system setting changed, such as the theme or the accent color.
    SettingsChanged,
    DisplaysChanged,
    Exit,
}

/// Events from the window procedure to the app, on the one UI thread.
#[derive(Clone)]
pub struct EventQueue {
    events: Rc<RefCell<VecDeque<NativeEvent>>>,
    wake: Rc<dyn Fn()>,
}

impl EventQueue {
    pub fn new(wake: impl Fn() + 'static) -> Self {
        Self {
            events: Rc::default(),
            wake: Rc::new(wake),
        }
    }

    fn push(&self, event: NativeEvent) {
        self.events.borrow_mut().push_back(event);
        (self.wake)();
    }

    #[must_use]
    pub fn pop(&self) -> Option<NativeEvent> {
        self.events.borrow_mut().pop_front()
    }
}

/// Turns the shell's callbacks into one activation per user action.
///
/// `NIN_SELECT`, `NIN_KEYSELECT`, and `WM_CONTEXTMENU` activate, and an
/// activation within the repeat window of the previous one is a repeat of it.
/// A double click's `WM_LBUTTONDBLCLK` always activates, as a double click,
/// and suppresses its trailing `NIN_SELECT`.
struct ActivationFilter {
    repeat: Duration,
    last: Option<Instant>,
    suppress_select_until: Option<Instant>,
}

impl ActivationFilter {
    fn accept(&mut self, event: u32, now: Instant) -> Option<Trigger> {
        match event {
            WM_LBUTTONDBLCLK => {
                self.suppress_select_until = Some(now + self.repeat);
                self.last = Some(now);
                Some(Trigger::DoubleClick)
            }
            NIN_SELECT
                if self
                    .suppress_select_until
                    .take()
                    .is_some_and(|until| now <= until) =>
            {
                None
            }
            NIN_SELECT | NIN_KEYSELECT | WM_CONTEXTMENU => {
                if self
                    .last
                    .is_some_and(|last| now.saturating_duration_since(last) <= self.repeat)
                {
                    return None;
                }
                self.last = Some(now);
                Some(if event == NIN_KEYSELECT {
                    Trigger::Keyboard
                } else {
                    Trigger::Click
                })
            }
            _ => None,
        }
    }
}

struct WindowState {
    queue: EventQueue,
    taskbar_created: u32,
    filter: ActivationFilter,
}

impl WindowState {
    /// Queues the event for a message and reports whether the message was
    /// consumed; unconsumed messages go to `DefWindowProcW`.
    fn handle(&mut self, message: u32, wparam: WPARAM, lparam: LPARAM) -> bool {
        let event = match message {
            ICON_CALLBACK => {
                let callback = decode_notify_callback(lparam.0);
                let Some(trigger) = self.filter.accept(callback.event, Instant::now()) else {
                    return true;
                };
                NativeEvent::Icon(callback_point(wparam), trigger)
            }
            LAUNCH_MESSAGE => match Activation::from_code(wparam.0) {
                Some(activation) => NativeEvent::Launch(activation),
                None => return true,
            },
            // Signing out closes the engine's input when this process ends,
            // but not before Windows starts ending processes itself.
            WM_CLOSE => NativeEvent::Exit,
            WM_ENDSESSION if wparam.0 != 0 => NativeEvent::Exit,
            WM_SETTINGCHANGE => NativeEvent::SettingsChanged,
            WM_DISPLAYCHANGE => NativeEvent::DisplaysChanged,
            message if message == self.taskbar_created => NativeEvent::TaskbarCreated,
            _ => return false,
        };
        self.queue.push(event);
        true
    }
}

/// A hidden top-level window, not `HWND_MESSAGE`, so that it receives
/// broadcasts such as `TaskbarCreated`.
pub struct HiddenWindow {
    hwnd: HWND,
    instance: HINSTANCE,
    class_name: Vec<u16>,
    _state: Box<WindowState>,
}

impl HiddenWindow {
    pub fn create(queue: EventQueue) -> Result<Self> {
        let taskbar_created = unsafe { RegisterWindowMessageW(w!("TaskbarCreated")) };
        let mut state = Box::new(WindowState {
            queue,
            taskbar_created,
            filter: ActivationFilter {
                repeat: double_click_time(),
                last: None,
                suppress_select_until: None,
            },
        });
        let class_name = nul_terminated(&class_name());
        let instance = HINSTANCE(unsafe { GetModuleHandleW(None) }?.0);
        let class = WNDCLASSW {
            lpfnWndProc: Some(window_proc),
            hInstance: instance,
            lpszClassName: PCWSTR(class_name.as_ptr()),
            ..Default::default()
        };
        if unsafe { RegisterClassW(&class) } == 0 {
            return Err(Error::from_thread());
        }
        let pointer: *mut WindowState = &mut *state;
        let hwnd = unsafe {
            CreateWindowExW(
                WINDOW_EX_STYLE::default(),
                PCWSTR(class_name.as_ptr()),
                w!("SteamStation"),
                WINDOW_STYLE::default(),
                0,
                0,
                0,
                0,
                None,
                None,
                Some(instance),
                Some(pointer.cast()),
            )
        }?;
        let _ = unsafe { ChangeWindowMessageFilterEx(hwnd, taskbar_created, MSGFLT_ALLOW, None) };
        Ok(Self {
            hwnd,
            instance,
            class_name,
            _state: state,
        })
    }

    #[must_use]
    pub fn handle(&self) -> HWND {
        self.hwnd
    }

    /// Takes the foreground for the process while a tray activation allows
    /// it, so the popup shown next can have the focus.
    pub fn claim_foreground(&self) {
        let _ = unsafe { SetForegroundWindow(self.hwnd) };
    }
}

impl Drop for HiddenWindow {
    fn drop(&mut self) {
        let _ = unsafe { DestroyWindow(self.hwnd) };
        let _ = unsafe { UnregisterClassW(PCWSTR(self.class_name.as_ptr()), Some(self.instance)) };
    }
}

fn class_name() -> String {
    format!("SteamStationTray{}", instance_suffix())
}

/// Lets `process` bring windows to the front, as the engine does with Big
/// Picture. Windows allows it only to a process the user is using.
pub fn allow_foreground(process: u32) {
    let _ = unsafe { AllowSetForegroundWindow(process) };
}

/// Hands this launch's request to the running app. An exit is waited for, so
/// that an installer can replace the files afterwards. Returns false when the
/// running app can't take requests: it is still starting, or already exiting.
pub fn forward(activation: Activation) -> Result<bool> {
    let class_name = nul_terminated(&class_name());
    let Ok(hwnd) = (unsafe { FindWindowW(PCWSTR(class_name.as_ptr()), PCWSTR::null()) }) else {
        return Ok(false);
    };
    let mut process = 0;
    unsafe { GetWindowThreadProcessId(hwnd, Some(&mut process)) };
    allow_foreground(process);
    let running = (activation == Activation::Exit)
        .then(|| unsafe { OpenProcess(PROCESS_SYNCHRONIZE, false, process) }.ok())
        .flatten();
    unsafe {
        PostMessageW(
            Some(hwnd),
            LAUNCH_MESSAGE,
            WPARAM(activation.code()),
            LPARAM(0),
        )
    }?;
    if let Some(running) = running {
        unsafe { WaitForSingleObject(running, EXIT_TIMEOUT_MS) };
        let _ = unsafe { CloseHandle(running) };
    }
    Ok(true)
}

pub fn show_error(message: &str) {
    let text = nul_terminated(message);
    unsafe {
        MessageBoxW(
            None,
            PCWSTR(text.as_ptr()),
            w!("SteamStation"),
            MB_OK | MB_ICONERROR,
        )
    };
}

unsafe extern "system" fn window_proc(
    hwnd: HWND,
    message: u32,
    wparam: WPARAM,
    lparam: LPARAM,
) -> LRESULT {
    if message == WM_NCCREATE {
        let create = unsafe { &*(lparam.0 as *const CREATESTRUCTW) };
        unsafe { SetWindowLongPtrW(hwnd, GWLP_USERDATA, create.lpCreateParams as isize) };
    }
    let state = unsafe { GetWindowLongPtrW(hwnd, GWLP_USERDATA) } as *mut WindowState;
    // SAFETY: the pointer is the `HiddenWindow`'s boxed state, which outlives
    // the window, and the procedure runs only on the window's own thread.
    if let Some(state) = unsafe { state.as_mut() }
        && state.handle(message, wparam, lparam)
    {
        return LRESULT(0);
    }
    unsafe { DefWindowProcW(hwnd, message, wparam, lparam) }
}
