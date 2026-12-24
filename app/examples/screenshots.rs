//! Renders the tray popup and the pages of Settings offscreen, in the light
//! and dark themes, and writes them as PNG files to the directory given on
//! the command line:
//!
//! ```text
//! cargo run --example screenshots -- ../docs/images
//! ```
//!
//! They show the made-up station in `tests/fixtures/engine/state.json`,
//! drawn by the app's own views.

use cpui::{App, Bitmap, ClipboardImage, Theme, Ui};
use cpui_test::{Harness, Setup};
use std::{fs, path::Path, process::ExitCode};
use steamstation::{
    station::Station,
    ui::{
        popup,
        settings::{Page, Settings},
        theme::{Accent, Look},
    },
};

const SCALE: f32 = 1.5;

fn main() -> ExitCode {
    let Some(directory) = std::env::args_os().nth(1) else {
        eprintln!("usage: screenshots <output directory>");
        return ExitCode::from(2);
    };
    match render_all(Path::new(&directory)) {
        Ok(()) => ExitCode::SUCCESS,
        Err(error) => {
            eprintln!("{error}");
            ExitCode::FAILURE
        }
    }
}

fn render_all(directory: &Path) -> Result<(), String> {
    fs::create_dir_all(directory)
        .map_err(|error| format!("failed to create {}: {error}", directory.display()))?;
    let (light, dark) = look().themes();
    for (name, theme) in [("light", light), ("dark", dark)] {
        save(&popup(theme), &directory.join(format!("popup-{name}.png")))?;
        for (page, file) in [
            (Page::Overview, "overview"),
            (Page::Screen, "play-screen"),
            (Page::Sound, "sound"),
            (Page::Tv, "tv-control"),
            (Page::General, "general"),
        ] {
            save(
                &settings(theme, page),
                &directory.join(format!("{file}-{name}.png")),
            )?;
        }
    }
    Ok(())
}

fn look() -> Look {
    Look::windows_11(Accent::WINDOWS_DEFAULT)
}

fn station() -> Station {
    let state = include_str!("../../tests/fixtures/engine/state.json");
    Station {
        state: Some(serde_json::from_str(state).expect("the fixture is a state")),
        down: None,
    }
}

struct PopupApp {
    station: Station,
    height: f32,
}

impl App for PopupApp {
    fn ui(&mut self, ui: &mut Ui<'_>) {
        self.height = popup::show(ui, &look(), &self.station, &mut false).content_height;
    }
}

struct SettingsApp {
    station: Station,
    settings: Settings,
}

impl App for SettingsApp {
    fn ui(&mut self, ui: &mut Ui<'_>) {
        self.settings.ui(ui, &look(), &self.station, true);
    }
}

fn render<A: App>(theme: Theme, (width, height): (f32, f32), app: A) -> Harness<A> {
    let setup = Setup::new().size(width, height).scale(SCALE).theme(theme);
    let mut harness = Harness::with(setup.fonts(look().font_set()), app);
    harness.frame();
    harness.settle();
    harness
}

fn popup(theme: Theme) -> Harness<PopupApp> {
    let width = look().sizes.popup_width;
    let app = || PopupApp {
        station: station(),
        height: 0.0,
    };
    // Laid out tall once, then rendered at the height it asks for, as the
    // tray does.
    let height = render(theme, (width, 2000.0), app()).app.height.ceil();
    render(theme, (width, height), app())
}

fn settings(theme: Theme, page: Page) -> Harness<SettingsApp> {
    let station = station();
    let app = SettingsApp {
        settings: Settings::new(page, &station),
        station,
    };
    render(theme, look().sizes.settings_window, app)
}

fn save<A: App>(harness: &Harness<A>, path: &Path) -> Result<(), String> {
    let snapshot = harness.snapshot();
    let rgba = snapshot
        .pixels
        .iter()
        .flat_map(|&pixel| {
            let [_, red, green, blue] = pixel.to_be_bytes();
            [red, green, blue, 0xff]
        })
        .collect::<Vec<_>>();
    let png = Bitmap::from_rgba(snapshot.width, snapshot.height, rgba)
        .as_ref()
        .and_then(ClipboardImage::from_bitmap)
        .ok_or("the snapshot is empty")?
        .into_png();
    fs::write(path, png).map_err(|error| format!("failed to write {}: {error}", path.display()))
}
