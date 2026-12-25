//! Windows calls that block. They run on threads of their own, and what
//! changes something runs one piece at a time.

use super::log::Log;
use std::{
    any::Any,
    borrow::Cow,
    error, fmt,
    marker::PhantomData,
    panic::{self, AssertUnwindSafe},
    sync::{
        Arc,
        mpsc::{self, Receiver, RecvTimeoutError, TryRecvError},
    },
    thread,
    time::Duration,
};
use tokio::{
    sync::Mutex,
    task::{JoinError, spawn_blocking},
    time::timeout,
};
use windows::Win32::System::Com::{COINIT, CoInitializeEx, CoUninitialize};

/// Why something could not be done, as a sentence for the user. What Windows
/// said about it, if anything, is the source.
#[derive(Debug)]
pub struct Error {
    sentence: Cow<'static, str>,
    source: Option<windows::core::Error>,
}

pub type Result<T> = std::result::Result<T, Error>;

const GIVEN_UP: &str = "The request was given up.";

impl Error {
    /// Of work that stopped because nobody waits for it any more.
    pub fn given_up() -> Self {
        GIVEN_UP.into()
    }

    pub fn is_given_up(&self) -> bool {
        self.sentence == GIVEN_UP
    }

    /// The sentence and what Windows said, for the log.
    pub fn in_full(&self) -> String {
        match &self.source {
            Some(source) => format!("{self} {source}"),
            None => self.to_string(),
        }
    }

    pub fn windows(sentence: impl Into<Cow<'static, str>>, source: windows::core::Error) -> Self {
        Self {
            sentence: sentence.into(),
            source: Some(source),
        }
    }
}

impl From<&'static str> for Error {
    fn from(sentence: &'static str) -> Self {
        Self {
            sentence: sentence.into(),
            source: None,
        }
    }
}

impl From<String> for Error {
    fn from(sentence: String) -> Self {
        Self {
            sentence: sentence.into(),
            source: None,
        }
    }
}

impl From<windows::core::Error> for Error {
    /// Leaves the words to Windows.
    fn from(error: windows::core::Error) -> Self {
        Self::windows(error.message(), error)
    }
}

impl fmt::Display for Error {
    fn fmt(&self, formatter: &mut fmt::Formatter<'_>) -> fmt::Result {
        formatter.write_str(&self.sentence)
    }
}

impl error::Error for Error {
    fn source(&self) -> Option<&(dyn error::Error + 'static)> {
        self.source.as_ref().map(|error| error as _)
    }
}

/// How long a call that should be quick may take.
const QUICK: Duration = Duration::from_secs(5);

/// Gives up `work` that Windows does not answer in time.
pub async fn quick<T>(work: impl Future<Output = Result<T>>) -> Result<T> {
    let answer = timeout(QUICK, work).await;
    answer.unwrap_or_else(|_| Err("Windows did not answer in time.".into()))
}

/// Runs `work` on another thread. Without an owner for the result it still
/// runs to its end.
pub async fn run<T: Send + 'static>(work: impl FnOnce() -> T + Send + 'static) -> T {
    spawn_blocking(work).await.unwrap_or_else(rethrow)
}

pub fn rethrow<T>(error: JoinError) -> T {
    // Only a runtime that is ending cancels work run this way, and it polls
    // nothing any more.
    panic::resume_unwind(error.into_panic())
}

/// Lends `T` to one piece of blocking work at a time.
pub struct Exclusive<T> {
    lent: Arc<Mutex<T>>,
    log: Arc<Log>,
}

impl<T: Default + Send + 'static> Exclusive<T> {
    /// The log gets what goes wrong in work that was given up.
    pub fn new(log: Arc<Log>) -> Self {
        Self {
            lent: Arc::default(),
            log,
        }
    }

    /// Runs `work` once all work before it has ended. Dropping the future does
    /// not end work that has begun, it only tells it through [`Caller`]; the
    /// next piece still waits until it has ended.
    pub async fn run<R: Send + 'static>(
        &self,
        work: impl FnOnce(&mut T, &Caller) -> Result<R> + Send + 'static,
    ) -> Result<R> {
        let mut lent = Arc::clone(&self.lent).lock_owned().await;
        let log = Arc::clone(&self.log);
        let (_waiting, caller) = mpsc::channel();
        let mut outcome = run(move || {
            let caller = Caller(caller);
            // `T` is as whole after a panic as after an error.
            let result = panic::catch_unwind(AssertUnwindSafe(|| {
                caller.check()?;
                work(&mut lent, &caller)
            }));
            Outcome {
                result: Some(result),
                log,
            }
        })
        .await;
        let result = outcome.result.take().expect("only taken here");
        result.unwrap_or_else(|panic| panic::resume_unwind(panic))
    }

    /// Waits until the work that was begun before has ended.
    pub async fn idle(&self) {
        drop(self.lent.lock().await);
    }
}

/// What came of some work. If nobody is left to take it, a failure goes to the
/// log.
struct Outcome<R> {
    result: Option<thread::Result<Result<R>>>,
    log: Arc<Log>,
}

impl<R> Drop for Outcome<R> {
    fn drop(&mut self) {
        let failure = match &self.result {
            Some(Ok(Err(error))) if !error.is_given_up() => error.in_full(),
            Some(Err(panic)) => format!("Panicked: {}", panic_text(&**panic)),
            _ => return,
        };
        self.log.error("AbandonedWorkFailed", &failure);
    }
}

pub fn panic_text(panic: &(dyn Any + Send)) -> &str {
    let text = panic.downcast_ref::<String>().map(String::as_str);
    text.or_else(|| panic.downcast_ref::<&str>().copied())
        .unwrap_or("without a text")
}

/// Whoever waits for the work, which may be given up at any time.
pub struct Caller(Receiver<()>);

impl Caller {
    /// Fails once nobody waits for the work any more.
    pub fn check(&self) -> Result<()> {
        match self.0.try_recv() {
            Err(TryRecvError::Disconnected) => Err(Error::given_up()),
            _ => Ok(()),
        }
    }

    /// Lets `time` pass, or fails as soon as nobody waits any more.
    pub fn pause(&self, time: Duration) -> Result<()> {
        match self.0.recv_timeout(time) {
            Err(RecvTimeoutError::Disconnected) => Err(Error::given_up()),
            _ => Ok(()),
        }
    }
}

/// COM on this thread, for as long as the value lives. It can't leave the
/// thread, which the pointer sees to.
pub struct Com(PhantomData<*const ()>);

impl Com {
    pub fn start(kind: COINIT) -> windows::core::Result<Self> {
        // SAFETY: every success is paired with the call in `drop`, on the same
        // thread, as the value is not `Send`.
        unsafe { CoInitializeEx(None, kind) }.ok()?;
        Ok(Self(PhantomData))
    }
}

impl Drop for Com {
    fn drop(&mut self) {
        // SAFETY: undoes the successful call in `start`.
        unsafe { CoUninitialize() };
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::engine::storage::DataFolder;
    use std::{fs, sync::mpsc::Sender};
    use tempfile::TempDir;
    use tokio::time::{sleep, timeout};
    use windows::Win32::Foundation::E_ACCESSDENIED;

    /// Longer than any test takes.
    const LONG: Duration = Duration::from_secs(60);

    fn exclusive<T: Default + Send + 'static>() -> (TempDir, Exclusive<T>) {
        let folder = tempfile::tempdir().expect("a folder");
        let log = Log::new(&DataFolder::new(folder.path()));
        (folder, Exclusive::new(Arc::new(log)))
    }

    fn logged(folder: &TempDir) -> String {
        let log = DataFolder::new(folder.path()).logs().join("app.jsonl");
        fs::read_to_string(log).unwrap_or_default()
    }

    /// Begins work that notes its start and end, and drops it once it runs.
    async fn abandon(
        exclusive: &Exclusive<Vec<&'static str>>,
        work: impl FnOnce(&Caller) -> Result<()> + Send + 'static,
    ) {
        let (begun, mut started) = tokio::sync::mpsc::unbounded_channel();
        let running = exclusive.run(move |notes, caller| {
            notes.push("begins");
            begun.send(()).expect("the test waits");
            let result = work(caller);
            notes.push("ends");
            result
        });
        tokio::select! {
            _ = running => panic!("the work waits for its caller to go"),
            _ = started.recv() => {}
        }
    }

    async fn notes(exclusive: &Exclusive<Vec<&'static str>>) -> Vec<&'static str> {
        timeout(LONG, exclusive.run(|notes, _| Ok(notes.clone())))
            .await
            .expect("the abandoned work ended")
            .expect("the notes")
    }

    #[tokio::test]
    async fn abandoned_work_ends_before_the_next_begins() {
        let (_folder, exclusive) = exclusive();
        let (finish, finished): (Sender<()>, _) = mpsc::channel();
        let work = move |_: &Caller| {
            finished.recv().expect("a word");
            Ok(())
        };
        abandon(&exclusive, work).await;

        let idle = exclusive.idle();
        tokio::pin!(idle);
        let early = timeout(Duration::from_millis(50), &mut idle).await;
        assert!(early.is_err(), "idle beside the abandoned work");
        let next = notes(&exclusive);
        tokio::pin!(next);
        let early = timeout(Duration::from_millis(50), &mut next).await;
        assert!(early.is_err(), "began beside the abandoned work");
        finish.send(()).expect("the abandoned work still runs");
        idle.await;
        assert_eq!(next.await, ["begins", "ends"]);
    }

    #[tokio::test]
    async fn abandoned_work_stops_waiting_at_once() {
        let (folder, exclusive) = exclusive();
        abandon(&exclusive, |caller| {
            assert!(caller.pause(LONG * 60).is_err());
            caller.check()
        })
        .await;
        assert_eq!(notes(&exclusive).await, ["begins", "ends"]);
        // That it was given up is nothing to log. The outcome is dropped a
        // moment after the work, when nothing else holds the log.
        while Arc::strong_count(&exclusive.log) > 1 {
            sleep(Duration::from_millis(1)).await;
        }
        assert_eq!(logged(&folder), "");
    }

    #[tokio::test]
    async fn a_failure_reaches_whoever_waits_or_else_the_log() {
        let (folder, exclusive) = exclusive();
        let refused = || Error::windows("Not switched.", E_ACCESSDENIED.into());
        let error = exclusive.run(move |_, _| Err::<(), _>(refused())).await;
        assert_eq!(error.expect_err("refused").to_string(), "Not switched.");
        assert_eq!(logged(&folder), "");

        abandon(&exclusive, move |caller| {
            assert!(caller.pause(LONG).is_err());
            Err(refused())
        })
        .await;
        abandon(&exclusive, |caller| {
            assert!(caller.pause(LONG).is_err());
            panic!("a slip")
        })
        .await;
        let all = ["Not switched.", "0x80070005", "a slip"];
        let complete = async {
            while !all.iter().all(|part| logged(&folder).contains(part)) {
                sleep(Duration::from_millis(1)).await;
            }
        };
        timeout(LONG, complete).await.expect("both in the log");
        assert_eq!(logged(&folder).lines().count(), 2);
    }

    #[tokio::test]
    async fn work_abandoned_before_its_turn_never_runs() {
        let (_folder, exclusive) = exclusive();
        let (finish, finished): (Sender<()>, _) = mpsc::channel();
        let work = move |_: &Caller| {
            finished.recv().expect("a word");
            Ok(())
        };
        abandon(&exclusive, work).await;
        let queued = exclusive.run(|notes, _| {
            notes.push("queued");
            Ok(())
        });
        assert!(timeout(Duration::from_millis(20), queued).await.is_err());
        finish.send(()).expect("the abandoned work still runs");
        assert_eq!(notes(&exclusive).await, ["begins", "ends"]);
    }

    #[tokio::test]
    async fn work_that_has_a_caller_can_pause() {
        let (_folder, exclusive) = exclusive::<()>();
        let work = |(): &mut (), caller: &Caller| caller.pause(Duration::from_millis(1));
        assert!(exclusive.run(work).await.is_ok());
    }
}
