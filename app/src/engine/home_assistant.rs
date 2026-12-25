//! Home Assistant's REST API, as far as the TV needs it.

use super::{settings::Control, token::TokenStore};
use crate::protocol::Choice;
use reqwest::{Client, Method, StatusCode, Url, redirect::Policy};
use serde_json::{Map, Value};
use std::{fmt, io, time::Duration};
use tokio::time::timeout;

/// How long one request may take, from connecting to the last byte.
const REQUEST_LIMIT: Duration = Duration::from_secs(10);
/// The feature flag of a remote that can switch its device on and off.
const ACTIVITY: i64 = 4;

pub struct HomeAssistant {
    client: Client,
    address: Url,
    tokens: TokenStore,
}

#[derive(Debug)]
pub enum Error {
    NoAddress,
    NoToken,
    /// The token could not be read or decrypted.
    Token(io::Error),
    Connection(String),
    TimedOut,
    Status(StatusCode),
    /// The answer is not Home Assistant's.
    Unreadable,
    /// Home Assistant knows the entity but reports no state for it.
    NoState,
}

impl Error {
    #[must_use]
    pub fn rejects_token(&self) -> bool {
        matches!(
            self,
            Self::NoToken | Self::Status(StatusCode::UNAUTHORIZED | StatusCode::FORBIDDEN)
        )
    }
}

impl fmt::Display for Error {
    fn fmt(&self, formatter: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::NoAddress => formatter.write_str("Enter a valid Home Assistant URL."),
            Self::NoToken => formatter.write_str("A Home Assistant token is not stored."),
            Self::Token(error) => error.fmt(formatter),
            Self::Connection(reason) => formatter.write_str(reason),
            Self::TimedOut => formatter.write_str("Home Assistant did not answer in time."),
            Self::Status(status) => {
                write!(formatter, "Home Assistant returned {}.", status.as_u16())
            }
            Self::Unreadable => {
                formatter.write_str("The address answered, but not as Home Assistant does.")
            }
            Self::NoState => formatter.write_str("Home Assistant returned no state."),
        }
    }
}

impl std::error::Error for Error {}

impl HomeAssistant {
    pub fn new(control: &Control, tokens: TokenStore) -> Result<Self, Error> {
        let address = control.address().ok_or(Error::NoAddress)?;
        let client = Client::builder()
            // Following a redirect could take the token, or the exception for
            // the certificate, to another host.
            .redirect(Policy::none())
            // Home Assistant is on the user's own network, and a proxy could
            // read the token.
            .no_proxy()
            .tls_danger_accept_invalid_certs(control.allow_untrusted_certificate)
            .tls_danger_accept_invalid_hostnames(control.allow_untrusted_certificate)
            .build()
            .map_err(|error| Error::Connection(reason(&error, &address)))?;
        Ok(Self {
            client,
            address,
            tokens,
        })
    }

    /// Checks that the address is Home Assistant's and takes the token.
    pub async fn check(&self) -> Result<(), Error> {
        self.send(Method::GET, &[""], None).await.map(drop)
    }

    /// Checks the connection and lists the remotes that can switch a TV, those
    /// that look most like one first. An error is the sentence to show.
    pub async fn remotes(&self) -> Result<Vec<Choice>, String> {
        self.check().await.map_err(|error| match error {
            Error::TimedOut => "Connection timed out.".to_owned(),
            error if error.rejects_token() => "Authentication failed.".to_owned(),
            error => error.to_string(),
        })?;
        let entities = self
            .send(Method::GET, &["states"], None)
            .await
            .map_err(|error| error.to_string())?;
        let mut remotes: Vec<(u8, Choice)> = entities
            .as_array()
            .ok_or_else(|| Error::Unreadable.to_string())?
            .iter()
            .filter_map(remote)
            .collect();
        remotes.sort_by(|(left_score, left), (right_score, right)| {
            right_score
                .cmp(left_score)
                .then_with(|| left.id.cmp(&right.id))
        });
        Ok(remotes.into_iter().map(|(_, remote)| remote).collect())
    }

    /// The state of an entity, empty when Home Assistant has none to tell.
    pub async fn state(&self, entity: &str) -> Result<String, Error> {
        let answer = self.send(Method::GET, &["states", entity], None).await?;
        match answer.get("state") {
            Some(Value::String(state)) => Ok(state.clone()),
            Some(Value::Null) => Ok(String::new()),
            _ => Err(Error::NoState),
        }
    }

    pub async fn call(&self, domain: &str, service: &str, data: Value) -> Result<(), Error> {
        self.send(Method::POST, &["services", domain, service], Some(data))
            .await
            .map(drop)
    }

    async fn send(
        &self,
        method: Method,
        path: &[&str],
        body: Option<Value>,
    ) -> Result<Value, Error> {
        #[cfg(test)]
        let _time = super::fake_home_assistant::HeldTime::new();
        let token = self
            .tokens
            .read()
            .map_err(Error::Token)?
            .filter(|token| !token.trim().is_empty())
            .ok_or(Error::NoToken)?;
        let mut request = self
            .client
            .request(method, self.url(path))
            .bearer_auth(token);
        if let Some(body) = body {
            request = request.json(&body);
        }
        let exchange = async {
            let response = request.send().await?;
            Ok((response.status(), response.bytes().await?))
        };
        let (status, content) = timeout(REQUEST_LIMIT, exchange)
            .await
            .map_err(|_| Error::TimedOut)?
            .map_err(|error| Error::Connection(reason(&error, &self.address)))?;
        if !status.is_success() {
            return Err(Error::Status(status));
        }
        if content.trim_ascii().is_empty() {
            return Ok(Value::Object(Map::new()));
        }
        serde_json::from_slice(&content).map_err(|_| Error::Unreadable)
    }

    /// The address of an endpoint. Whatever an entity is called, it stays one
    /// part of the path.
    fn url(&self, path: &[&str]) -> Url {
        let mut url = self.address.join("api/").expect("a valid relative path");
        url.path_segments_mut()
            .expect("an http address has a path")
            .pop_if_empty()
            .extend(path);
        url
    }
}

/// A remote to offer, with how much it looks like a TV.
fn remote(entity: &Value) -> Option<(u8, Choice)> {
    let id = entity["entity_id"].as_str()?;
    let attributes = &entity["attributes"];
    if !id.starts_with("remote.") || attributes["supported_features"].as_i64()? & ACTIVITY == 0 {
        return None;
    }
    let name = attributes["friendly_name"].as_str();
    let class = attributes["device_class"].as_str();
    let text = format!(
        "{id} {} {}",
        name.unwrap_or_default(),
        class.unwrap_or_default()
    )
    .to_lowercase();
    let mut score = 0;
    if text.contains("google") || text.contains("android") {
        score += 2;
    }
    if text.contains("tv") {
        score += 1;
    }
    let remote = Choice {
        id: id.to_owned(),
        name: name.unwrap_or(id).to_owned(),
    };
    Some((score, remote))
}

/// What Windows says about a failed connection, without the layers above it.
fn reason(error: &reqwest::Error, address: &Url) -> String {
    let mut cause: &dyn std::error::Error = error;
    while let Some(source) = cause.source() {
        cause = source;
    }
    let text = cause.to_string();
    let text = text.split(" (os error ").next().unwrap_or(&text);
    let host = address.host_str().unwrap_or_default();
    let port = address.port_or_known_default().unwrap_or_default();
    format!("{text} ({host}:{port})")
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::engine::{
        fake_home_assistant::{FakeHomeAssistant, Reply, Request, TOKEN},
        settings::Settings,
        storage::DataFolder,
    };
    use rustls::{
        ServerConfig, ServerConnection, StreamOwned,
        crypto::ring,
        pki_types::{PrivateKeyDer, PrivatePkcs8KeyDer},
    };
    use serde_json::json;
    use std::{
        io::{Read, Write},
        net::TcpListener,
        sync::Arc,
        thread,
    };
    use tokio::{net::TcpSocket, time::advance};

    fn connect(fake: &FakeHomeAssistant) -> HomeAssistant {
        HomeAssistant::new(&fake.settings().control, fake.tokens()).expect("an address")
    }

    fn api(states: Value) -> impl FnMut(&Request) -> Reply {
        move |request| match request.path.as_str() {
            "/api/" => Reply::Json(json!({ "message": "API running." })),
            "/api/states" => Reply::Json(states.clone()),
            _ => Reply::Status(404),
        }
    }

    #[tokio::test(start_paused = true)]
    async fn remotes_that_can_switch_a_tv_are_listed_likely_ones_first() {
        let entity = |id: &str, name: Option<&str>, features: i64| {
            json!({
                "entity_id": id,
                "state": "on",
                "attributes": { "friendly_name": name, "supported_features": features }
            })
        };
        let fake = FakeHomeAssistant::start(api(json!([
            entity("remote.hub", Some("Hub"), 4),
            entity("remote.b", Some("Bedroom TV"), 5),
            entity("remote.a", Some("Attic tv"), 4),
            entity("remote.shield", Some("Android TV"), 4),
            entity("remote.plain", None, 4),
            entity("remote.learn_only_tv", Some("Learning TV"), 1),
            entity("media_player.google_tv", Some("Google TV"), 389),
            { "entity_id": "remote.no_attributes_tv", "state": "on" },
        ])))
        .await;
        let remotes = connect(&fake).remotes().await.expect("remotes");
        let listed: Vec<(&str, &str)> = remotes
            .iter()
            .map(|remote| (remote.id.as_str(), remote.name.as_str()))
            .collect();
        assert_eq!(
            listed,
            [
                ("remote.shield", "Android TV"),
                ("remote.a", "Attic tv"),
                ("remote.b", "Bedroom TV"),
                ("remote.hub", "Hub"),
                ("remote.plain", "remote.plain"),
            ]
        );
        let token = format!("Bearer {TOKEN}");
        for request in fake.requests() {
            assert_eq!(request.authorization.as_ref(), Some(&token));
        }
    }

    #[tokio::test(start_paused = true)]
    async fn a_connection_that_fails_says_why() {
        for (reply, message) in [
            (
                (|| Reply::Status(401)) as fn() -> Reply,
                "Authentication failed.",
            ),
            (|| Reply::Status(403), "Authentication failed."),
            (|| Reply::Status(502), "Home Assistant returned 502."),
            (
                || Reply::Text("<html>"),
                "The address answered, but not as Home Assistant does.",
            ),
        ] {
            let fake = FakeHomeAssistant::start(move |_| reply()).await;
            let error = connect(&fake).remotes().await.expect_err("refused");
            assert_eq!(error, message);
        }

        let fake = FakeHomeAssistant::start(api(json!([]))).await;
        fake.tokens().remove().expect("removed");
        let error = connect(&fake).remotes().await.expect_err("no token");
        assert_eq!(error, "Authentication failed.");

        // Nobody listens on a port that is only taken.
        let taken = TcpSocket::new_v4().expect("a socket");
        let any = "127.0.0.1:0".parse().expect("an address");
        taken.bind(any).expect("a port");
        let address = taken.local_addr().expect("an address");
        let fake = FakeHomeAssistant::start(api(json!([]))).await;
        let mut control = fake.settings().control;
        control.base_url = format!("http://{address}");
        let home_assistant = HomeAssistant::new(&control, fake.tokens()).expect("an address");
        let error = home_assistant.remotes().await.expect_err("no one there");
        assert!(error.ends_with(&format!(". ({address})")), "{error}");
        assert!(!error.contains("os error"), "{error}");
    }

    #[tokio::test(start_paused = true)]
    async fn a_request_that_is_not_answered_ends_after_ten_seconds() {
        let fake = FakeHomeAssistant::start(|_| Reply::Never).await;
        let home_assistant = connect(&fake);
        let asking = tokio::spawn(async move { home_assistant.remotes().await });
        while fake.requests().is_empty() {
            tokio::task::yield_now().await;
        }
        advance(Duration::from_secs(9)).await;
        assert!(!asking.is_finished());
        advance(Duration::from_secs(2)).await;
        let error = asking.await.expect("no panic").expect_err("no answer");
        assert_eq!(error, "Connection timed out.");
    }

    #[tokio::test(start_paused = true)]
    async fn a_redirect_takes_the_token_nowhere() {
        let other = FakeHomeAssistant::start(api(json!([]))).await;
        let to = format!("http://{}/api/", other.address);
        let fake = FakeHomeAssistant::start(move |_| Reply::Redirect(to.clone())).await;
        let error = connect(&fake).remotes().await.expect_err("not followed");
        assert_eq!(error, "Home Assistant returned 302.");
        assert!(other.requests().is_empty());
    }

    #[tokio::test(start_paused = true)]
    async fn a_proxy_gets_nothing() {
        let proxy = FakeHomeAssistant::start(api(json!([]))).await;
        // SAFETY: always sound on Windows. No client here uses it.
        unsafe { std::env::set_var("HTTP_PROXY", format!("http://{}", proxy.address)) };
        let fake = FakeHomeAssistant::start(api(json!([]))).await;
        connect(&fake).remotes().await.expect("remotes");
        assert_eq!(fake.paths(), ["/api/", "/api/states"]);
        assert!(proxy.requests().is_empty());
    }

    #[tokio::test(start_paused = true)]
    async fn an_entity_is_one_part_of_the_path_below_the_address() {
        let fake = FakeHomeAssistant::start(|_| Reply::Json(json!({ "state": null }))).await;
        let mut control = fake.settings().control;
        control.base_url.push_str("/home/");
        let home_assistant = HomeAssistant::new(&control, fake.tokens()).expect("an address");
        let state = home_assistant.state("remote.tv/../x?y").await;
        assert_eq!(state.expect("no state"), "");
        assert_eq!(fake.paths(), ["/home/api/states/remote.tv%2F..%2Fx%3Fy"]);
    }

    /// Answers one request behind a certificate nobody vouches for.
    #[expect(deprecated, reason = "a test server needs no post-quantum keys")]
    fn start_untrusted() -> String {
        let key = rcgen::generate_simple_self_signed(["other.invalid".to_owned()]).expect("a key");
        let config = ServerConfig::builder_with_provider(Arc::new(ring::default_provider()))
            .with_safe_default_protocol_versions()
            .expect("known versions")
            .with_no_client_auth()
            .with_single_cert(
                vec![key.cert.der().clone()],
                PrivateKeyDer::from(PrivatePkcs8KeyDer::from(key.signing_key.serialize_der())),
            )
            .expect("a certificate");
        let listener = TcpListener::bind("127.0.0.1:0").expect("a port");
        let address = listener.local_addr().expect("an address");
        thread::spawn(move || {
            let (stream, _) = listener.accept().expect("a client");
            let session = ServerConnection::new(Arc::new(config)).expect("a session");
            let mut stream = StreamOwned::new(session, stream);
            // Fails when the client refuses the certificate.
            if stream.read(&mut [0; 4096]).is_ok() {
                let _ = stream.write_all(
                    b"HTTP/1.1 200 OK\r\nContent-Length: 14\r\nConnection: close\r\n\r\n{\"state\":\"on\"}",
                );
                stream.conn.send_close_notify();
                let _ = stream.flush();
            }
        });
        format!("https://{address}")
    }

    #[tokio::test]
    async fn an_untrusted_certificate_is_accepted_only_when_allowed() {
        let folder = tempfile::tempdir().expect("a folder");
        let tokens = TokenStore::new(&DataFolder::new(folder.path()));
        tokens.store(TOKEN).expect("stored");
        let mut control = Settings::default().control;

        control.base_url = start_untrusted();
        let strict = HomeAssistant::new(&control, tokens.clone()).expect("an address");
        let error = strict.state("remote.tv").await.expect_err("untrusted");
        assert!(matches!(error, Error::Connection(_)), "{error}");

        control.base_url = start_untrusted();
        control.allow_untrusted_certificate = true;
        let lenient = HomeAssistant::new(&control, tokens).expect("an address");
        assert_eq!(lenient.state("remote.tv").await.expect("allowed"), "on");
    }
}
