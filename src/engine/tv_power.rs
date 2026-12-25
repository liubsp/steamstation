//! Turns the TV on and off, one after the other.
//!
//! A TV that is told to go off still says that it is on for a while, and may
//! ignore being turned on meanwhile. So turning it off runs to its end, whoever
//! gives it up, and is not asked for twice: for some TVs that is a power key,
//! which would turn them on again.

use super::{
    blocking::rethrow,
    station::{Pc, Station},
    tv::{PowerError, Tv},
};
use std::rc::Rc;
use tokio::task::spawn_local;

impl<P: Pc> Station<P> {
    /// Turns the TV off, or waits for the end of that if it has begun.
    pub async fn turn_off(&self, tv: &Rc<Tv>) -> Result<(), PowerError> {
        let mut going_off = self.going_off.lock().await;
        // Nobody waited for the end of that one, and the TV may be on again.
        going_off.take_if(|end| end.is_finished());
        let tv = Rc::clone(tv);
        let end = going_off
            .get_or_insert_with(|| spawn_local(async move { tv.turn_off().await }))
            .await;
        *going_off = None;
        end.unwrap_or_else(rethrow)
    }

    /// Waits for the end of turning the TV off, before it is turned on.
    pub async fn wait_until_off(&self) {
        let mut going_off = self.going_off.lock().await;
        if let Some(end) = going_off.as_mut() {
            self.report("Waiting for the TV to finish turning off.");
            // How it ended does not matter to what turns it on.
            let _ = end.await;
            *going_off = None;
        }
    }
}
