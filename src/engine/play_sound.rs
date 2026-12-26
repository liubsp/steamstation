//! The sound output of Play mode, and the way back to the one before it.
//!
//! Outputs come and go for some seconds after a change of the screens, and
//! Windows picks others meanwhile. So in both directions a task beside the
//! switch keeps looking for the wanted output, and only the first look is
//! waited for.
//!
//! The output to go back to is saved before anything changes, and forgotten
//! once it is back, so that it outlives the engine.

use super::{
    blocking::Error,
    sound::Sound,
    sound_devices::{AudioDevice, choose, same_id},
    station::{Pc, Station},
};
use crate::protocol::Mode;
use std::{io, rc::Rc, time::Duration};
use tokio::{
    sync::oneshot,
    task::AbortHandle,
    time::{Instant, sleep},
};

const LOOKING: Duration = Duration::from_secs(30);
/// Shorter than the gaps in which an output goes and comes back.
const BETWEEN_LOOKS: Duration = Duration::from_millis(250);
/// How long outputs have to be there for a move between them to count as the
/// user's.
const STEADY: Duration = Duration::from_secs(2);
/// How long a new default has to stay, as Windows may leave an output a little
/// before it lists it as gone.
const HELD: Duration = Duration::from_secs(1);

/// The task that looks for an output.
pub(super) struct Looking {
    /// The output to go back to, or `None` in Play mode.
    way_back: Option<AudioDevice>,
    task: AbortHandle,
}

/// What a look found.
#[derive(Clone, Copy, PartialEq, Eq)]
enum Found {
    /// A wanted output, which is in use now.
    Wanted,
    Nothing,
    /// The user has chosen another meanwhile.
    ByHand,
}

/// What the looks before found.
struct Seen {
    default: Option<String>,
    /// The connected outputs, and since when each look has found them.
    since: Vec<(String, Instant)>,
    /// The output the default seems to have been moved to by hand, and when.
    moved: Option<(String, Instant)>,
}

/// The output the user seems to have chosen, and since when. That is a guess:
/// Windows moves the default when outputs come and go, so a move counts only
/// while both outputs have been there for some time. In doubt it was Windows,
/// as the user can choose again, but nothing looks on after a choice.
fn moved_by_hand(before: &Seen, current: &Seen, now: Instant) -> Option<(String, Instant)> {
    let steady = |id: &str| find(&current.since, id).is_some_and(|(_, at)| now - *at >= STEADY);
    let (from, to) = (before.default.as_deref()?, current.default.as_deref()?);
    if same_id(from, to) || !steady(from) || !steady(to) {
        return None;
    }
    let earlier = before.moved.clone().filter(|(id, _)| same_id(id, to));
    Some(earlier.unwrap_or_else(|| (to.to_owned(), now)))
}

fn find<'a>(list: &'a [(String, Instant)], id: &str) -> Option<&'a (String, Instant)> {
    list.iter().find(|(it, _)| same_id(it, id))
}

impl<P: Pc> Station<P> {
    /// Saves the output in use as the one to go back to, before the screens
    /// change and outputs go with them. Returns whether Play mode may change
    /// the output.
    pub async fn save_way_back(&self, priority: &[AudioDevice]) -> bool {
        self.stop_play_sound();
        self.new_way_back.set(false);
        let returning = self.returning_to();
        let read = match &returning {
            Some(output) => Some((Vec::new(), Some(output.id.clone()))),
            None if priority.is_empty() => return true,
            None => self.read_outputs().await,
        };
        // What is saved in Play mode already is from before it.
        let kept = returning.is_none()
            && self.look(|view| {
                let saved = &view.settings.audio.pending_restore_device_id;
                view.shown_mode() == Mode::Play && saved.is_some()
            });
        let is_new = read.is_some() && returning.is_none() && !kept;
        let saved = match read {
            Some((connected, before)) if !kept => self.save_output(&connected, before),
            _ => Ok(()),
        };
        self.new_way_back.set(is_new && saved.is_ok());
        self.stop_looking();
        if let Err(error) = &saved {
            self.warn(&format!("Audio output was not changed: {error}"));
        }
        saved.is_ok()
    }

    /// Reads the output in use once more, before the screens change or are
    /// brought back without having changed. The screens may have slept when
    /// Play mode began, and have woken since.
    pub async fn update_way_back(&self) {
        if !self.new_way_back.get() {
            return;
        }
        let mut found = None;
        // Play mode does not wait for a default that keeps moving.
        for _ in 0..4 {
            // One that is gone is still the way back: the TV may have taken it.
            let moved = self.read_outputs().await.filter(|(connected, default)| {
                let saved = self.look(|view| view.settings.audio.way_back());
                default.is_some()
                    && saved.is_none_or(|saved| {
                        *default != Some(saved.id.clone())
                            && connected.iter().any(|it| same_id(&it.id, &saved.id))
                    })
            });
            let Some((connected, default)) = moved else {
                break;
            };
            if found == default {
                if let Err(error) = self.save_output(&connected, default) {
                    self.log.error("SettingsWriteFailed", &error);
                }
                break;
            }
            found = default;
            sleep(HELD).await;
        }
        self.new_way_back.set(false);
    }

    fn save_output(&self, connected: &[AudioDevice], default: Option<String>) -> io::Result<()> {
        self.edit(|settings| {
            settings.audio.observe(connected);
            if default.is_some() {
                settings.audio.pending_restore_device_id = default;
            }
        })
    }

    /// Plays through the first connected output of `priority`.
    pub async fn use_play_sound(self: &Rc<Self>, priority: &[AudioDevice]) {
        if !priority.is_empty() {
            self.look_for(priority.to_vec(), None).await;
        }
    }

    /// Goes back to the output from before Play mode.
    pub async fn restore_sound(self: &Rc<Self>) {
        let saved = || self.look(|view| view.settings.audio.way_back());
        if let Some(output) = self.returning_to().or_else(saved) {
            self.look_for(vec![output.clone()], Some(output)).await;
        }
    }

    /// Play mode ends, and its output is not wanted any more.
    pub fn stop_play_sound(&self) {
        if self.returning_to().is_none() {
            self.stop_looking();
        }
    }

    /// The output that is still looked for to go back to. It may be in use, but
    /// can be lost again.
    fn returning_to(&self) -> Option<AudioDevice> {
        let looking = self.looking.borrow();
        let looking = looking.as_ref().filter(|it| !it.task.is_finished())?;
        looking.way_back.clone()
    }

    fn stop_looking(&self) {
        if let Some(looking) = self.looking.take() {
            looking.task.abort();
        }
    }

    /// Looks for the first connected output of `wanted`, and waits only for the
    /// first look.
    async fn look_for(self: &Rc<Self>, wanted: Vec<AudioDevice>, way_back: Option<AudioDevice>) {
        self.stop_looking();
        let (looked, first_look) = oneshot::channel();
        let (station, back) = (Rc::clone(self), way_back.is_some());
        let task = self.start("LookForSound", async move {
            station.keep_looking(&wanted, back, looked).await;
            Ok(())
        });
        self.looking.replace(Some(Looking { way_back, task }));
        // An error only says that there was no first look.
        let _ = first_look.await;
    }

    async fn keep_looking(&self, wanted: &[AudioDevice], back: bool, looked: oneshot::Sender<()>) {
        let end = Instant::now() + LOOKING;
        let mut looked = Some(looked);
        let mut seen = None;
        let mut trouble = String::new();
        loop {
            let found = self.look_once(wanted, back, &mut seen).await;
            if let Err(error) = &found
                && trouble != error.to_string()
            {
                trouble = error.to_string();
                let what = if back { "restored" } else { "changed" };
                self.warn(&format!("Audio output was not {what}: {trouble}"));
            }
            if let Some(looked) = looked.take() {
                let _ = looked.send(());
            }
            if let Ok(Found::ByHand) = found {
                self.log.info("SoundChosenByHand", "");
                return;
            }
            if Instant::now() >= end {
                if back && let Ok(Found::Nothing) = found {
                    self.give_up_way_back();
                }
                return;
            }
            sleep(BETWEEN_LOOKS).await;
        }
    }

    fn give_up_way_back(&self) {
        self.warn(
            "The previous audio output is no longer available, so the current output was kept.",
        );
        if let Err(error) = self.edit(|settings| settings.audio.pending_restore_device_id = None) {
            self.log.error("SettingsWriteFailed", &error);
        }
    }

    /// Plays through the first connected output of `wanted`, unless the user
    /// has chosen another since `seen`.
    async fn look_once(
        &self,
        wanted: &[AudioDevice],
        back: bool,
        seen: &mut Option<Seen>,
    ) -> Result<Found, Error> {
        // After an error nothing is known of the time before.
        let before = seen.take();
        let (mut connected, default) = self.outputs().await?;
        let now = Instant::now();
        self.show(|view| (view.sounds, view.sound_error) = (Some(connected.clone()), None));
        let is_default = |id: &str| default.as_deref().is_some_and(|it| same_id(it, id));
        // Of several with the wanted name, the one in use will do.
        connected.sort_by_key(|output| !is_default(&output.id));
        let output = choose(wanted, &connected);
        let is_used = output.is_some_and(|output| is_default(&output.id));
        let since = connected.iter().map(|output| {
            let known = before.as_ref().and_then(|it| find(&it.since, &output.id));
            (output.id.clone(), known.map_or(now, |(_, since)| *since))
        });
        let mut current = Seen {
            default: default.clone(),
            since: since.collect(),
            moved: None,
        };
        if let Some(before) = before.filter(|_| !is_used) {
            current.moved = moved_by_hand(&before, &current, now);
            if current.moved.is_some() {
                current.default = before.default;
            }
        }
        let found = match &current.moved {
            Some((_, at)) if now - *at < HELD => {
                *seen = Some(current);
                return Ok(Found::Nothing);
            }
            Some(_) => Found::ByHand,
            None => {
                if let Some(output) = output.filter(|_| !is_used) {
                    self.pc.sound().set_default(&output.id).await?;
                    self.log.info("SoundOutputChanged", &output.name);
                    current.default = Some(output.id.clone());
                }
                *seen = Some(current);
                output.map_or(Found::Nothing, |_| Found::Wanted)
            }
        };
        self.edit(|settings| {
            settings.audio.observe(&connected);
            if back {
                let missing = wanted.first().filter(|_| found == Found::Nothing);
                settings.audio.pending_restore_device_id = missing.map(|it| it.id.clone());
            }
        })
        .map_err(|error: io::Error| error.to_string())?;
        Ok(found)
    }

    async fn read_outputs(&self) -> Option<(Vec<AudioDevice>, Option<String>)> {
        let read = self.outputs().await;
        read.inspect_err(|error| self.log.error("SoundReadFailed", &error.in_full()))
            .ok()
    }

    /// The connected outputs and the id of the default one.
    async fn outputs(&self) -> Result<(Vec<AudioDevice>, Option<String>), Error> {
        let sound = self.pc.sound();
        Ok((sound.list().await?, sound.default_output().await?))
    }
}
