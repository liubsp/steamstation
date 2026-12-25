//! Finds the window of Steam's Big Picture and brings it to the front.

use std::{cell::LazyCell, collections::HashMap, path::Path, process};
use windows::{
    Win32::{
        Foundation::{HWND, LPARAM, WPARAM},
        System::{
            Diagnostics::ToolHelp::{
                CreateToolhelp32Snapshot, PROCESSENTRY32W, Process32FirstW, Process32NextW,
                TH32CS_SNAPPROCESS,
            },
            Threading::{
                AttachThreadInput, GetCurrentThreadId, OpenProcess, PROCESS_NAME_WIN32,
                PROCESS_QUERY_LIMITED_INFORMATION, QueryFullProcessImageNameW,
            },
        },
        UI::{
            Input::KeyboardAndMouse::SetFocus,
            WindowsAndMessaging::{
                BringWindowToTop, EnumWindows, GetClassNameW, GetForegroundWindow, GetWindowTextW,
                GetWindowThreadProcessId, IsWindowVisible, IsZoomed, SMTO_ABORTIFHUNG, SW_MAXIMIZE,
                SWP_NOMOVE, SWP_NOSIZE, SWP_SHOWWINDOW, SendMessageTimeoutW, SetForegroundWindow,
                SetWindowPos, ShowWindowAsync, WM_NULL,
            },
        },
    },
    core::{BOOL, Owned, PWSTR},
};

/// How far up a window's process may descend from Steam.
const MAX_ANCESTORS: usize = 4;
/// How long a program may take to answer, in milliseconds.
const ANSWER: u32 = 200;

/// A visible window.
struct Window {
    handle: HWND,
    process: u32,
    class: String,
    title: String,
}

pub fn is_open() -> bool {
    let parents = LazyCell::new(parents);
    let parent = |process| parents.get(&process).copied();
    windows()
        .iter()
        .any(|window| is_big_picture(window, process_name, parent))
}

/// Whether Big Picture now is maximized and in front.
pub fn bring_to_front() -> bool {
    windows()
        .iter()
        .find(|window| {
            has_big_picture_title(window)
                && process_name(window.process).is_some_and(|name| is_steam(&name))
        })
        .is_some_and(|window| activate(window.handle))
}

/// Tells Big Picture by its title, its kind of window and its process, which is
/// one of Steam's or was started by one.
fn is_big_picture(
    window: &Window,
    name: impl Fn(u32) -> Option<String>,
    parent: impl Fn(u32) -> Option<u32>,
) -> bool {
    if !has_big_picture_title(window) {
        return false;
    }
    let Some(process) = name(window.process) else {
        return false;
    };
    if !window.class.eq_ignore_ascii_case("SDL_app") {
        return process.eq_ignore_ascii_case("steamwebhelper");
    }
    let mut ancestors = std::iter::successors(Some(window.process), |process| {
        parent(*process).filter(|parent| *parent != 0)
    })
    .skip(1)
    .take(MAX_ANCESTORS)
    .map_while(&name);
    is_steam(&process) || ancestors.any(|ancestor| is_steam(&ancestor))
}

fn has_big_picture_title(window: &Window) -> bool {
    window.title.to_ascii_lowercase().contains("big picture")
}

fn is_steam(process: &str) -> bool {
    process.eq_ignore_ascii_case("steam") || process.eq_ignore_ascii_case("steamwebhelper")
}

/// The visible windows of other programs, the front one first.
fn windows() -> Vec<Window> {
    unsafe extern "system" fn collect(window: HWND, handles: LPARAM) -> BOOL {
        // SAFETY: `EnumWindows` passes on the pointer given below, during its
        // call only.
        let handles = unsafe { &mut *(handles.0 as *mut Vec<HWND>) };
        handles.push(window);
        true.into()
    }
    let mut handles: Vec<HWND> = Vec::new();
    // SAFETY: the vector outlives the call, which alone uses it.
    let _ = unsafe { EnumWindows(Some(collect), LPARAM(&raw mut handles as isize)) };
    handles.into_iter().filter_map(visible).collect()
}

fn visible(handle: HWND) -> Option<Window> {
    let mut process = 0;
    let mut class = [0; 512];
    let mut title = [0; 512];
    // SAFETY: a handle may be of a window that is gone, which only fails.
    unsafe {
        if !IsWindowVisible(handle).as_bool()
            || GetWindowThreadProcessId(handle, Some(&mut process)) == 0
            // Windows asks the thread of an own window for its title, and that
            // thread may be waiting for this one.
            || process == process::id()
        {
            return None;
        }
        let class_length = GetClassNameW(handle, &mut class);
        let title_length = GetWindowTextW(handle, &mut title);
        Some(Window {
            handle,
            process,
            class: text(&class, class_length),
            title: text(&title, title_length),
        })
    }
}

fn text(buffer: &[u16], length: i32) -> String {
    String::from_utf16_lossy(&buffer[..usize::try_from(length).unwrap_or(0)])
}

/// The name of a process' program, without `.exe`.
fn process_name(process: u32) -> Option<String> {
    let mut path = [0; 1024];
    let mut length = path.len() as u32;
    // SAFETY: the length is that of the buffer. The handle is closed with its
    // owner.
    unsafe {
        let process =
            Owned::new(OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, process).ok()?);
        QueryFullProcessImageNameW(
            *process,
            PROCESS_NAME_WIN32,
            PWSTR(path.as_mut_ptr()),
            &mut length,
        )
        .ok()?;
    }
    let path = String::from_utf16_lossy(&path[..length as usize]);
    Some(Path::new(&path).file_stem()?.to_str()?.to_owned())
}

/// The parent of every process. Empty if they can't be read.
fn parents() -> HashMap<u32, u32> {
    let mut parents = HashMap::new();
    let mut entry = PROCESSENTRY32W {
        dwSize: size_of::<PROCESSENTRY32W>() as u32,
        ..Default::default()
    };
    // SAFETY: the entry has its size, and the snapshot is closed with its owner.
    unsafe {
        let Ok(snapshot) = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0) else {
            return parents;
        };
        let snapshot = Owned::new(snapshot);
        let mut read = Process32FirstW(*snapshot, &mut entry);
        while read.is_ok() {
            parents.insert(entry.th32ProcessID, entry.th32ParentProcessID);
            read = Process32NextW(*snapshot, &mut entry);
        }
    }
    parents
}

/// Shares the input of this thread with another, which lets it take the focus
/// from there.
struct SharedInput {
    own: u32,
    other: u32,
}

impl SharedInput {
    fn with(other: u32) -> Option<Self> {
        // SAFETY: takes plain numbers, and is undone in `drop`.
        unsafe {
            let own = GetCurrentThreadId();
            (other != 0 && other != own && AttachThreadInput(own, other, true).as_bool())
                .then_some(Self { own, other })
        }
    }
}

impl Drop for SharedInput {
    fn drop(&mut self) {
        // SAFETY: undoes the call that made the value.
        let _ = unsafe { AttachThreadInput(self.own, self.other, false) };
    }
}

/// Whether the program of a window takes messages.
fn answers(window: HWND) -> bool {
    // SAFETY: takes any window handle, and this message asks for nothing.
    let answer = unsafe {
        SendMessageTimeoutW(
            window,
            WM_NULL,
            WPARAM(0),
            LPARAM(0),
            SMTO_ABORTIFHUNG,
            ANSWER,
            None,
        )
    };
    answer.0 != 0
}

fn activate(window: HWND) -> bool {
    // SAFETY: all of these take any window handle, also one that is gone.
    unsafe {
        let front = GetForegroundWindow();
        let mut process = 0;
        // Zero, as for no window, if there is none in front.
        let foreground = GetWindowThreadProcessId(front, Some(&mut process));
        // Windows lets the program in front choose the next one, so an own
        // window needs no shared input. Its thread may be waiting for this one.
        let other = foreground != 0 && process != process::id();
        // With shared input the calls below wait for both programs, and if one
        // of them hangs, so does the other.
        if (other && !answers(front)) || !answers(window) {
            return false;
        }
        let _foreground = other.then(|| SharedInput::with(foreground));
        let _target = SharedInput::with(GetWindowThreadProcessId(window, None));
        // Whether they worked shows in the end.
        let _ = ShowWindowAsync(window, SW_MAXIMIZE);
        let _ = SetWindowPos(
            window,
            None,
            0,
            0,
            0,
            0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW,
        );
        let _ = BringWindowToTop(window);
        let _ = SetForegroundWindow(window);
        let _ = SetFocus(Some(window));
        IsZoomed(window).as_bool() && GetForegroundWindow() == window
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn window(class: &str, title: &str) -> Window {
        Window {
            handle: HWND::default(),
            process: 1,
            class: class.to_owned(),
            title: title.to_owned(),
        }
    }

    fn no_parent(_: u32) -> Option<u32> {
        panic!("the ancestors decide nothing here")
    }

    #[test]
    fn big_picture_is_told_by_title_kind_and_process() {
        let of = |process: &str, class, title| {
            is_big_picture(
                &window(class, title),
                |_| Some(process.to_owned()),
                no_parent,
            )
        };
        assert!(of("steam", "SDL_app", "Steam Big Picture"));
        assert!(of(
            "SteamWebHelper",
            "Chrome_WidgetWin_0",
            "Steam big picture mode"
        ));
        assert!(!of("steam", "SDL_app", "Steam"));
        assert!(!of("steam", "OtherClass", "Steam Big Picture"));
        assert!(!of("steamwebhelper", "Chrome_WidgetWin_0", "Store"));
        assert!(!of("other", "OtherClass", "Steam Big Picture"));
    }

    #[test]
    fn a_program_started_by_steam_counts() {
        let of = |names: &[(u32, &str)], parents: &[(u32, u32)]| {
            is_big_picture(
                &window("SDL_app", "Big Picture"),
                |id| names.iter().find(|it| it.0 == id).map(|it| it.1.to_owned()),
                |id| parents.iter().find(|it| it.0 == id).map(|it| it.1),
            )
        };
        let names = [(1, "child"), (2, "launcher"), (3, "steam")];
        assert!(of(&names, &[(1, 2), (2, 3)]));
        assert!(!of(&names, &[(1, 2), (2, 0)]));
        // Its own or a process above it has just ended.
        assert!(!of(&names[1..], &[(1, 2), (2, 3)]));
        assert!(!of(&[(1, "child"), (3, "steam")], &[(1, 2), (2, 3)]));
        // Process ids are used again, so that parents may lead in a circle.
        assert!(!of(&names, &[(1, 2), (2, 1)]));
    }

    #[test]
    fn a_process_has_a_name_and_a_parent() {
        let own = std::process::id();
        let program = std::env::current_exe().expect("this program");
        assert_eq!(
            process_name(own).as_deref(),
            program.file_stem().and_then(|name| name.to_str())
        );
        assert!(parents().contains_key(&own));
    }
}
