//! The sound outputs of this PC, and the one Windows plays through.

use super::{
    blocking::{Com, Error, Exclusive, Result, quick},
    log::Log,
    sound_devices::AudioDevice,
};
use std::{ffi::c_void, future::Future, sync::Arc};
use windows::{
    Win32::{
        Devices::FunctionDiscovery::PKEY_Device_FriendlyName,
        Foundation::ERROR_NOT_FOUND,
        Media::Audio::{
            DEVICE_STATE_ACTIVE, ERole, IMMDevice, IMMDeviceEnumerator, MMDeviceEnumerator,
            eCommunications, eConsole, eMultimedia, eRender,
        },
        System::{
            Com::{
                CLSCTX_ALL, COINIT_MULTITHREADED, CoCreateInstance, CoTaskMemFree, STGM_READ,
                StructuredStorage::PROPVARIANT,
            },
            Variant::VT_LPWSTR,
        },
    },
    core::{GUID, HRESULT, HSTRING, IUnknown, IUnknown_Vtbl, PCWSTR, interface},
};

pub trait Sound {
    /// The outputs that can be played through now.
    fn list(&self) -> impl Future<Output = Result<Vec<AudioDevice>>>;

    /// The id of the output Windows plays through, if there is any.
    fn default_output(&self) -> impl Future<Output = Result<Option<String>>>;

    /// Makes the output the one for everything: programs, media and calls.
    fn set_default(&self, id: &str) -> impl Future<Output = Result<()>>;
}

/// The outputs of this PC. Reading waits for a change that was given up too: a
/// default read before it lands would be wrong a moment later. No switch waits
/// long for a sound service that hangs.
pub struct WindowsSound {
    calls: Exclusive<()>,
}

impl WindowsSound {
    /// The log gets what goes wrong in a call that was given up.
    #[must_use]
    pub fn new(log: Arc<Log>) -> Self {
        Self {
            calls: Exclusive::new(log),
        }
    }
}

impl Sound for WindowsSound {
    async fn list(&self) -> Result<Vec<AudioDevice>> {
        quick(self.calls.run(|(), _| list())).await
    }

    async fn default_output(&self) -> Result<Option<String>> {
        quick(self.calls.run(|(), _| default_output())).await
    }

    async fn set_default(&self, id: &str) -> Result<()> {
        let id = HSTRING::from(id);
        quick(self.calls.run(move |(), _| set_default(&id))).await
    }
}

/// The error for something Windows refused to do.
fn refused(action: &str) -> impl FnOnce(windows::core::Error) -> Error {
    move |error| {
        Error::windows(
            format!("Windows could not {action} (0x{:08X}).", error.code().0),
            error,
        )
    }
}

fn com() -> Result<Com> {
    Ok(Com::start(COINIT_MULTITHREADED)?)
}

fn enumerator() -> Result<IMMDeviceEnumerator> {
    // SAFETY: called with COM started, as by all callers here.
    Ok(unsafe { CoCreateInstance(&MMDeviceEnumerator, None, CLSCTX_ALL) }?)
}

fn list() -> Result<Vec<AudioDevice>> {
    let _com = com()?;
    let enumerator = enumerator()?;
    // SAFETY: plain calls on live interfaces.
    unsafe {
        let outputs = enumerator
            .EnumAudioEndpoints(eRender, DEVICE_STATE_ACTIVE)
            .map_err(refused("list audio outputs"))?;
        let count = outputs.GetCount().map_err(refused("count audio outputs"))?;
        (0..count)
            .map(|index| {
                let output = outputs
                    .Item(index)
                    .map_err(refused("read an audio output"))?;
                let id = id(&output).map_err(refused("read an audio output id"))?;
                let name = name(&output).unwrap_or_else(|| id.clone());
                Ok(AudioDevice { id, name })
            })
            .collect()
    }
}

fn default_output() -> Result<Option<String>> {
    let _com = com()?;
    // SAFETY: a plain call on a live interface.
    match unsafe { enumerator()?.GetDefaultAudioEndpoint(eRender, eConsole) } {
        Ok(output) => id(&output)
            .map(Some)
            .map_err(refused("read the default audio output id")),
        Err(error) if error.code() == ERROR_NOT_FOUND.to_hresult() => Ok(None),
        Err(error) => Err(refused("read the default audio output")(error)),
    }
}

fn set_default(id: &HSTRING) -> Result<()> {
    let _com = com()?;
    // SAFETY: COM is started. The class is the one that has the interface.
    let policy: IPolicyConfig =
        unsafe { CoCreateInstance(&POLICY_CONFIG_CLIENT, None, CLSCTX_ALL) }?;
    for (role, name) in [
        (eConsole, "Console"),
        (eMultimedia, "Multimedia"),
        (eCommunications, "Communications"),
    ] {
        // SAFETY: the id ends with a zero and outlives the call.
        unsafe { policy.set_default_endpoint(PCWSTR(id.as_ptr()), role) }
            .ok()
            .map_err(refused(&format!("set the default audio output ({name})")))?;
    }
    Ok(())
}

fn id(output: &IMMDevice) -> windows::core::Result<String> {
    // SAFETY: the returned text is copied before it is freed.
    unsafe {
        let text = output.GetId()?;
        let id = text.to_hstring().to_string_lossy();
        CoTaskMemFree(Some(text.as_ptr().cast()));
        Ok(id)
    }
}

/// The name Windows shows for the output, if it has one.
fn name(output: &IMMDevice) -> Option<String> {
    // SAFETY: a plain call on a live interface.
    let value: PROPVARIANT = unsafe {
        output
            .OpenPropertyStore(STGM_READ)
            .and_then(|properties| properties.GetValue(&PKEY_Device_FriendlyName))
    }
    .ok()?;
    if value.vt() != VT_LPWSTR {
        return None;
    }
    // SAFETY: a value of this kind holds a pointer to a text ending with a
    // zero, or null. The value frees it when dropped.
    unsafe {
        let text = value.Anonymous.Anonymous.Anonymous.pwszVal;
        (!text.is_null()).then(|| text.to_hstring().to_string_lossy())
    }
}

const POLICY_CONFIG_CLIENT: GUID = GUID::from_u128(0x870af99c_171d_4f9e_af0d_e63df40c2bc9);

/// The only way to change the default output. Windows has it since version 7
/// but documents it nowhere, so no crate defines it. Its place in the list is
/// what finds a method, so those not used here have to be listed.
#[interface("f8679f50-850a-41cf-9c72-430f290290c8")]
unsafe trait IPolicyConfig: IUnknown {
    fn get_mix_format(&self, device: PCWSTR, format: *mut *mut c_void) -> HRESULT;
    fn get_device_format(&self, device: PCWSTR, default: i32, format: *mut *mut c_void) -> HRESULT;
    fn reset_device_format(&self, device: PCWSTR) -> HRESULT;
    fn set_device_format(&self, device: PCWSTR, format: *mut c_void, mix: *mut c_void) -> HRESULT;
    fn get_processing_period(
        &self,
        device: PCWSTR,
        default: i32,
        default_period: *mut i64,
        minimum_period: *mut i64,
    ) -> HRESULT;
    fn set_processing_period(&self, device: PCWSTR, period: *mut i64) -> HRESULT;
    fn get_share_mode(&self, device: PCWSTR, mode: *mut c_void) -> HRESULT;
    fn set_share_mode(&self, device: PCWSTR, mode: *mut c_void) -> HRESULT;
    fn get_property_value(&self, device: PCWSTR, key: *const c_void, value: *mut c_void)
    -> HRESULT;
    fn set_property_value(&self, device: PCWSTR, key: *const c_void, value: *mut c_void)
    -> HRESULT;
    fn set_default_endpoint(&self, device: PCWSTR, role: ERole) -> HRESULT;
    fn set_endpoint_visibility(&self, device: PCWSTR, visible: i32) -> HRESULT;
}
