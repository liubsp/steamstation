//! The sound output of Play mode, and the way back to the one before it.
//!
//! The output to go back to is saved before the first change, and forgotten
//! once it is back, so that it outlives the engine.

use super::{
    blocking::Error,
    sound::Sound,
    sound_devices::{AudioDevice, choose, same_id},
    station::{Pc, Station},
};
use std::{io, time::Duration};
use tokio::time::sleep;

/// HDMI outputs may appear some seconds after the picture.
const LATE_LOOKS: u32 = 30;
const BETWEEN_LOOKS: Duration = Duration::from_secs(1);

impl<P: Pc> Station<P> {
    /// The current output, or `None` if there is none or it can't be read.
    pub async fn default_sound(&self) -> Option<String> {
        let output = self.pc.sound().default_output().await;
        output.unwrap_or_else(|error| {
            self.log.error("SoundReadFailed", &error.in_full());
            None
        })
    }

    /// Plays through the first connected output of `priority`, and returns
    /// which one that is.
    pub async fn use_play_sound(
        &self,
        priority: &[AudioDevice],
        before: Option<&str>,
    ) -> Option<String> {
        let mut applied = None;
        let changed = async {
            let connected = self.pc.sound().list().await?;
            self.edit(|settings| settings.audio.observe(&connected))
                .map_err(unsaved)?;
            self.use_better_sound(priority, &connected, before, &mut applied)
                .await
        };
        if let Err(error) = changed.await {
            self.warn(&format!("Audio output was not changed: {error}"));
        }
        applied
    }

    /// Saves the output to go back to. One that is saved already is from
    /// before a Play mode that was never left properly. It stays if Play mode's
    /// own output is still in use; else the user has chosen another since.
    fn save_way_back(&self, priority: &[AudioDevice], before: Option<&str>) -> io::Result<()> {
        let Some(before) = before else {
            return Ok(());
        };
        let of_play_mode = priority.iter().any(|device| same_id(&device.id, before));
        self.edit(|settings| {
            let saved = &mut settings.audio.pending_restore_device_id;
            if saved.is_none() || !of_play_mode {
                *saved = Some(before.to_owned());
            }
        })
    }

    /// Goes back to the output from before Play mode, if that changed it.
    pub async fn restore_sound(&self) {
        let saved = self.look(|view| view.settings.audio.pending_restore_device_id.clone());
        let Some(before) = saved else {
            return;
        };
        let restored = async {
            let connected = self.pc.sound().list().await?;
            if !connected.iter().any(|device| same_id(&device.id, &before)) {
                self.warn(
                    "The previous audio output is no longer available, so the current output was kept.",
                );
            } else if !is(self.pc.sound().default_output().await?.as_deref(), &before) {
                self.pc.sound().set_default(&before).await?;
            }
            self.edit(|settings| settings.audio.pending_restore_device_id = None)
                .map_err(unsaved)
        };
        if let Err(error) = restored.await {
            self.warn(&format!("Audio output was not restored: {error}"));
        }
    }

    /// Looks for a while whether an output appears that comes before `applied`.
    pub async fn await_better_sound(
        &self,
        priority: &[AudioDevice],
        before: Option<&str>,
        mut applied: Option<String>,
    ) {
        if priority.is_empty() {
            return;
        }
        for _ in 0..LATE_LOOKS {
            sleep(BETWEEN_LOOKS).await;
            let changed = async {
                let connected = self.pc.sound().list().await?;
                self.use_better_sound(priority, &connected, before, &mut applied)
                    .await
            };
            match changed.await {
                Ok(None) => {}
                Ok(Some(better)) => self.report(&format!(
                    "Audio output switched to {} when it became available.",
                    better.name
                )),
                Err(error) => {
                    self.warn(&format!("Audio output watching stopped: {error}"));
                    return;
                }
            }
        }
    }

    /// Plays through the first of `priority` that is connected, unless it does
    /// not come before `applied`, and returns it if that is a change.
    async fn use_better_sound<'a>(
        &self,
        priority: &'a [AudioDevice],
        connected: &[AudioDevice],
        before: Option<&str>,
        applied: &mut Option<String>,
    ) -> Result<Option<&'a AudioDevice>, Error> {
        let Some(chosen) = choose(priority, connected) else {
            return Ok(None);
        };
        let current = self.pc.sound().default_output().await?;
        if is(current.as_deref(), &chosen.id) {
            *applied = Some(chosen.id.clone());
            return Ok(None);
        }
        let rank = |id: &str| priority.iter().position(|device| same_id(&device.id, id));
        // The user may have chosen another meanwhile.
        if let Some(applied) = applied
            && rank(&chosen.id) >= rank(applied)
        {
            return Ok(None);
        }
        self.save_way_back(priority, before.or(current.as_deref()))
            .map_err(unsaved)?;
        self.pc.sound().set_default(&chosen.id).await?;
        *applied = Some(chosen.id.clone());
        Ok(Some(chosen))
    }
}

fn is(current: Option<&str>, id: &str) -> bool {
    current.is_some_and(|current| same_id(current, id))
}

fn unsaved(error: io::Error) -> Error {
    error.to_string().into()
}
