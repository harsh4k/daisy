use std::{
    io,
    os::windows::ffi::OsStringExt,
    path::{Path, PathBuf},
    process::Command,
    ptr,
    time::Duration,
};

use oliver_protocol::v1::EffectOutcome;
use windows_sys::Win32::{
    Foundation::{CloseHandle, ERROR_ALREADY_EXISTS, GetLastError, HANDLE, HWND, LPARAM},
    Storage::Packaging::Appx::GetPackageFamilyName,
    System::{
        RemoteDesktop::{
            ProcessIdToSessionId, WTS_CURRENT_SERVER_HANDLE, WTSActive, WTSConnectState,
            WTSFreeMemory, WTSQuerySessionInformationW,
        },
        StationsAndDesktops::{
            CloseDesktop, DESKTOP_READOBJECTS, GetUserObjectInformationW, OpenInputDesktop,
            UOI_NAME,
        },
        SystemInformation::{GetSystemDirectoryW, GetTickCount64},
        Threading::{
            CreateMutexW, OpenProcess, PROCESS_QUERY_LIMITED_INFORMATION,
            QueryFullProcessImageNameW,
        },
    },
    UI::WindowsAndMessaging::{
        EnumWindows, GetWindowThreadProcessId, IsWindowVisible, SMTO_ABORTIFHUNG,
        SendMessageTimeoutW, WM_NULL,
    },
};

const NOTEPAD_FAMILY: &str = "Microsoft.WindowsNotepad_8wekyb3d8bbwe";

pub struct WorkerLock(HANDLE);

impl WorkerLock {
    pub fn acquire() -> io::Result<Self> {
        let name: Vec<u16> = "Local\\OliverInteractiveWorker"
            .encode_utf16()
            .chain([0])
            .collect();
        // The name is NUL-terminated and the object uses the current user's security context.
        let mutex = unsafe { CreateMutexW(ptr::null(), 0, name.as_ptr()) };
        if mutex.is_null() {
            return Err(io::Error::last_os_error());
        }
        let existing = unsafe { GetLastError() } == ERROR_ALREADY_EXISTS;
        let lock = Self(mutex);
        if existing {
            return Err(io::Error::other(
                "An Oliver worker is already running in this session",
            ));
        }
        Ok(lock)
    }
}

impl Drop for WorkerLock {
    fn drop(&mut self) {
        unsafe { CloseHandle(self.0) };
    }
}

pub fn session_id() -> io::Result<u32> {
    let mut id = 0;
    if unsafe { ProcessIdToSessionId(std::process::id(), &mut id) } == 0 || id == 0 {
        return Err(io::Error::other(
            "An interactive Windows session is required",
        ));
    }
    Ok(id)
}

pub fn elapsed_clock_ms() -> u64 {
    unsafe { GetTickCount64() }
}

pub fn ready(session_id: u32, stop_path: &Path) -> bool {
    if stop_path.try_exists().unwrap_or(true) || !session_active(session_id) {
        return false;
    }
    // Access to the secure desktop is deliberately not requested beyond reading its name.
    let desktop = unsafe { OpenInputDesktop(0, 0, DESKTOP_READOBJECTS) };
    if desktop.is_null() {
        return false;
    }
    let mut name = [0u16; 64];
    let checked = unsafe {
        let result = GetUserObjectInformationW(
            desktop,
            UOI_NAME,
            name.as_mut_ptr().cast(),
            size_of_val(&name) as u32,
            ptr::null_mut(),
        );
        CloseDesktop(desktop);
        result != 0
    };
    checked && wide_string(&name).eq_ignore_ascii_case("Default")
}

fn session_active(session_id: u32) -> bool {
    let (mut buffer, mut bytes) = (ptr::null_mut(), 0);
    unsafe {
        if WTSQuerySessionInformationW(
            WTS_CURRENT_SERVER_HANDLE,
            session_id,
            WTSConnectState,
            &mut buffer,
            &mut bytes,
        ) == 0
            || buffer.is_null()
        {
            return false;
        }
        let active = bytes as usize >= size_of::<i32>()
            && buffer.cast::<i32>().read_unaligned() == WTSActive;
        WTSFreeMemory(buffer.cast());
        active
    }
}

pub async fn open_notepad(
    session_id: u32,
    stop_path: &Path,
    before_start: impl Fn() -> bool,
) -> EffectOutcome {
    let Some(exe) = system_notepad() else {
        return EffectOutcome::NotStarted;
    };
    if !ready(session_id, stop_path) || !before_start() {
        return EffectOutcome::NotStarted;
    }
    if visible_notepad(session_id, &exe) {
        return EffectOutcome::AlreadyOpen;
    }
    if !ready(session_id, stop_path) || !before_start() {
        return EffectOutcome::NotStarted;
    }
    if Command::new(&exe).spawn().is_err() {
        return EffectOutcome::NotStarted;
    }
    for _ in 0..32 {
        if !ready(session_id, stop_path) {
            break;
        }
        if visible_notepad(session_id, &exe) {
            return EffectOutcome::Opened;
        }
        tokio::time::sleep(Duration::from_millis(250)).await;
    }
    EffectOutcome::Unknown
}

fn system_notepad() -> Option<PathBuf> {
    let mut system = [0u16; 260];
    let copied = unsafe { GetSystemDirectoryW(system.as_mut_ptr(), system.len() as u32) } as usize;
    if copied == 0 || copied >= system.len() {
        return None;
    }
    Some(PathBuf::from(std::ffi::OsString::from_wide(&system[..copied])).join("notepad.exe"))
}

struct WindowSearch<'a> {
    session_id: u32,
    classic_exe: &'a Path,
    found: bool,
}

fn visible_notepad(session_id: u32, classic_exe: &Path) -> bool {
    let mut search = WindowSearch {
        session_id,
        classic_exe,
        found: false,
    };
    // EnumWindows invokes its callback synchronously while the search stays live.
    unsafe {
        EnumWindows(
            Some(check_window),
            (&mut search as *mut WindowSearch<'_>) as LPARAM,
        )
    };
    search.found
}

unsafe extern "system" fn check_window(window: HWND, context: LPARAM) -> i32 {
    let search = unsafe { &mut *(context as *mut WindowSearch<'_>) };
    if unsafe { IsWindowVisible(window) } == 0 {
        return 1;
    }
    let (mut pid, mut session) = (0, 0);
    unsafe {
        GetWindowThreadProcessId(window, &mut pid);
        if pid == 0 || ProcessIdToSessionId(pid, &mut session) == 0 || session != search.session_id
        {
            return 1;
        }
        let process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, 0, pid);
        if process.is_null() {
            return 1;
        }
        let matches = notepad_identity(process, search.classic_exe);
        CloseHandle(process);
        if matches {
            let mut ignored = 0;
            search.found =
                SendMessageTimeoutW(window, WM_NULL, 0, 0, SMTO_ABORTIFHUNG, 100, &mut ignored)
                    != 0;
        }
    }
    i32::from(!search.found)
}

fn notepad_identity(process: HANDLE, classic_exe: &Path) -> bool {
    let mut image = [0u16; 1024];
    let mut len = image.len() as u32;
    if unsafe { QueryFullProcessImageNameW(process, 0, image.as_mut_ptr(), &mut len) } == 0 {
        return false;
    }
    let image = String::from_utf16_lossy(&image[..len as usize]);
    if image.eq_ignore_ascii_case(&classic_exe.to_string_lossy()) {
        return true;
    }
    if !Path::new(&image)
        .file_name()
        .is_some_and(|name| name.eq_ignore_ascii_case("notepad.exe"))
    {
        return false;
    }
    let mut family = [0u16; 128];
    let mut len = family.len() as u32;
    (unsafe { GetPackageFamilyName(process, &mut len, family.as_mut_ptr()) }) == 0
        && wide_string(&family).eq_ignore_ascii_case(NOTEPAD_FAMILY)
}

fn wide_string(value: &[u16]) -> String {
    let len = value
        .iter()
        .position(|unit| *unit == 0)
        .unwrap_or(value.len());
    String::from_utf16_lossy(&value[..len])
}
