//! What the command line asks for.

/// One launch's request. A second launch hands its own to the running app.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Activation {
    OpenSettings,
    /// Settings, on the page that saves diagnostics.
    OpenDiagnostics,
    EnterPlay,
    EnterDesktop,
    ToggleAutomatic,
    /// Started by Windows at sign-in: opens Settings only if the user wants it.
    SignIn,
    /// Stay in the tray.
    Tray,
    Exit,
}

impl Activation {
    const ALL: [Self; 8] = [
        Self::OpenSettings,
        Self::OpenDiagnostics,
        Self::EnterPlay,
        Self::EnterDesktop,
        Self::ToggleAutomatic,
        Self::SignIn,
        Self::Tray,
        Self::Exit,
    ];

    /// The request of a command line without its program name. Of several
    /// switches, the first in the order below counts; without any known one,
    /// Settings opens.
    pub fn from_args<S: AsRef<str>>(args: impl IntoIterator<Item = S>) -> Self {
        let args: Vec<String> = args
            .into_iter()
            .map(|arg| arg.as_ref().to_ascii_lowercase())
            .collect();
        [
            ("--exit", Self::Exit),
            ("--enter-tv", Self::EnterPlay),
            ("--desktop", Self::EnterDesktop),
            ("--toggle-monitoring", Self::ToggleAutomatic),
            ("--toggle-pause", Self::ToggleAutomatic),
            ("--diagnostics", Self::OpenDiagnostics),
            ("--tray", Self::Tray),
            ("--startup", Self::SignIn),
        ]
        .into_iter()
        .find(|(switch, _)| args.iter().any(|arg| arg == switch))
        .map_or(Self::OpenSettings, |(_, activation)| activation)
    }

    /// The number that carries the request to the running app.
    #[must_use]
    pub fn code(self) -> usize {
        Self::ALL
            .iter()
            .position(|&known| known == self)
            .expect("every activation is listed")
    }

    #[must_use]
    pub fn from_code(code: usize) -> Option<Self> {
        Self::ALL.get(code).copied()
    }
}

#[cfg(test)]
mod tests {
    use super::Activation;

    #[test]
    fn switches_choose_what_a_launch_does() {
        let from = |line: &str| Activation::from_args(line.split_whitespace());
        assert_eq!(from(""), Activation::OpenSettings);
        assert_eq!(from("--settings"), Activation::OpenSettings);
        assert_eq!(from("--ENTER-TV"), Activation::EnterPlay);
        assert_eq!(from("--desktop"), Activation::EnterDesktop);
        assert_eq!(from("--toggle-pause"), Activation::ToggleAutomatic);
        assert_eq!(from("--startup"), Activation::SignIn);
        assert_eq!(from("--startup --tray"), Activation::Tray);
        assert_eq!(from("--enter-tv --exit"), Activation::Exit);
    }

    #[test]
    fn a_request_reaches_the_running_app_unchanged() {
        for activation in Activation::ALL {
            assert_eq!(Activation::from_code(activation.code()), Some(activation));
        }
        assert_eq!(Activation::from_code(99), None);
    }
}
