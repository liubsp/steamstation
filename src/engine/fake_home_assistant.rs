//! A Home Assistant for tests, on this PC only.

use super::{
    settings::{Settings, TCL_GOOGLE_TV},
    storage::DataFolder,
    token::TokenStore,
};
use serde_json::{Value, json};
use std::{
    future::pending,
    net::SocketAddr,
    sync::{Arc, Mutex, mpsc},
};
use tempfile::TempDir;
use tokio::{
    io::{AsyncBufReadExt, AsyncReadExt, AsyncWriteExt, BufReader},
    net::{TcpListener, TcpStream},
    task::spawn_blocking,
    time::Instant,
};

pub const TOKEN: &str = "invented-token";
pub const REMOTE: &str = "remote.invented_tv";

/// Keeps the paused clock of a test from jumping ahead while a request is on
/// its way: Tokio takes waiting for the network for having nothing to do. It
/// never jumps while blocking work runs, so some runs.
pub struct HeldTime(#[expect(dead_code, reason = "its end is the signal")] mpsc::Sender<()>);

impl HeldTime {
    pub fn new() -> Self {
        let (held, released) = mpsc::channel::<()>();
        spawn_blocking(move || released.recv());
        Self(held)
    }
}

#[derive(Clone, Debug)]
pub struct Request {
    pub method: String,
    pub path: String,
    pub authorization: Option<String>,
    pub body: Value,
    pub at: Instant,
}

pub enum Reply {
    Json(Value),
    Text(&'static str),
    Status(u16),
    Redirect(String),
    /// Keeps the connection open and says nothing. Time then stands still
    /// until the test advances it.
    Never,
}

pub struct FakeHomeAssistant {
    pub address: SocketAddr,
    requests: Arc<Mutex<Vec<Request>>>,
    folder: TempDir,
}

type Answer = Arc<Mutex<dyn FnMut(&Request) -> Reply + Send>>;

impl FakeHomeAssistant {
    pub async fn start(answer: impl FnMut(&Request) -> Reply + Send + 'static) -> Self {
        let listener = TcpListener::bind("127.0.0.1:0").await.expect("a port");
        let requests = Arc::new(Mutex::new(Vec::new()));
        let fake = Self {
            address: listener.local_addr().expect("an address"),
            requests: Arc::clone(&requests),
            folder: tempfile::tempdir().expect("a folder"),
        };
        fake.tokens().store(TOKEN).expect("a stored token");
        let answer: Answer = Arc::new(Mutex::new(answer));
        tokio::spawn(async move {
            while let Ok((stream, _)) = listener.accept().await {
                tokio::spawn(serve(stream, Arc::clone(&answer), Arc::clone(&requests)));
            }
        });
        fake
    }

    /// Settings that name this Home Assistant and the TV [`REMOTE`].
    pub fn settings(&self) -> Settings {
        let mut settings = Settings::default();
        settings.control.base_url = format!("http://{}", self.address);
        settings.control.power_entity_id = Some(REMOTE.to_owned());
        settings.control.state_entity_id = Some(REMOTE.to_owned());
        settings.input.provider_id = TCL_GOOGLE_TV.to_owned();
        settings.input.remote_entity_id = Some(REMOTE.to_owned());
        settings
    }

    /// The folder with the token.
    pub fn data(&self) -> DataFolder {
        DataFolder::new(self.folder.path())
    }

    /// A store that holds [`TOKEN`].
    pub fn tokens(&self) -> TokenStore {
        TokenStore::new(&self.data())
    }

    /// Everything asked so far.
    pub fn requests(&self) -> Vec<Request> {
        self.requests.lock().expect("the requests").clone()
    }

    /// The paths asked for so far.
    pub fn paths(&self) -> Vec<String> {
        self.requests().into_iter().map(|it| it.path).collect()
    }
}

/// Answers on one connection until the client closes it. A new one per request
/// would use up the ports of this PC when the tests run a few times in a row.
async fn serve(stream: TcpStream, answer: Answer, requests: Arc<Mutex<Vec<Request>>>) {
    let mut stream = BufReader::new(stream);
    while let Some(request) = read(&mut stream).await {
        requests.lock().expect("the requests").push(request.clone());
        let reply = answer.lock().expect("the answers")(&request);
        let (status, header, body) = match reply {
            Reply::Json(body) => (200, String::new(), body.to_string()),
            Reply::Text(body) => (200, String::new(), body.to_owned()),
            Reply::Status(status) => (status, String::new(), json!({}).to_string()),
            Reply::Redirect(to) => (302, format!("Location: {to}\r\n"), String::new()),
            Reply::Never => pending().await,
        };
        let reply = format!(
            "HTTP/1.1 {status} Fake\r\n{header}Content-Length: {}\r\n\r\n{body}",
            body.len()
        );
        // The client may have given up.
        let _ = stream.write_all(reply.as_bytes()).await;
    }
}

async fn read(stream: &mut BufReader<TcpStream>) -> Option<Request> {
    let mut lines = Vec::new();
    loop {
        let mut line = String::new();
        stream.read_line(&mut line).await.ok()?;
        match line.trim_end() {
            "" => break,
            line => lines.push(line.to_owned()),
        }
    }
    let header = |name: &str| {
        lines.iter().find_map(|line| {
            let (key, value) = line.split_once(": ")?;
            key.eq_ignore_ascii_case(name).then(|| value.to_owned())
        })
    };
    let length = header("content-length").map_or(0, |length| length.parse().expect("a length"));
    let mut body = vec![0; length];
    stream.read_exact(&mut body).await.ok()?;
    let mut start = lines.first()?.split(' ');
    Some(Request {
        method: start.next()?.to_owned(),
        path: start.next()?.to_owned(),
        authorization: header("authorization"),
        body: serde_json::from_slice(&body).unwrap_or_default(),
        at: Instant::now(),
    })
}
