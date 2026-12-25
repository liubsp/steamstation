//! What to change about the screens, decided from what Windows reports.

use super::Screen;
use crate::{
    engine::{
        blocking::{Error, Result},
        settings::DisplayQuality,
        sound_devices::same_id,
    },
    protocol::{Mode, Pins},
};
use std::collections::{HashMap, HashSet};
use windows::Win32::{
    Devices::Display::DISPLAYCONFIG_PATH_INFO, Foundation::LUID,
    Graphics::Gdi::DISPLAYCONFIG_PATH_ACTIVE,
};

/// A screen and how Windows reaches it.
#[derive(Clone, Debug)]
pub struct Found {
    pub screen: Screen,
    pub connected: bool,
    /// The name of the part of the desktop it shows, ended by a zero.
    pub source: [u16; 32],
    pub adapter: LUID,
    pub target: u32,
    /// Where its left top corner is on the desktop.
    pub position: Option<(i32, i32)>,
}

/// Windows lists every way to reach a screen. The one in use counts.
pub fn one_per_screen(found: Vec<Found>) -> Vec<Found> {
    let mut screens: Vec<Found> = Vec::new();
    for found in found {
        match screens
            .iter_mut()
            .find(|known| same_id(&known.screen.id, &found.screen.id))
        {
            Some(known) if found.screen.active && !known.screen.active => *known = found,
            Some(_) => {}
            None => screens.push(found),
        }
    }
    screens
}

/// The screens to leave on, of those that are connected. The desktop needs no
/// play screen, which may be unplugged by now.
pub fn wanted<'a>(screens: &'a [Found], to: Mode, play_screen: &str) -> Result<Vec<&'a Found>> {
    let (play, desktop): (Vec<_>, Vec<_>) = screens
        .iter()
        .filter(|found| found.connected)
        .partition(|found| same_id(&found.screen.id, play_screen));
    match to {
        Mode::Play if play.is_empty() => Err("The selected play screen is not connected.".into()),
        Mode::Play => Ok(play),
        Mode::Desktop if desktop.is_empty() => {
            Err("No desktop screen is connected besides the selected play screen.".into())
        }
        Mode::Desktop => Ok(desktop),
    }
}

/// `screen` and the screens that are on.
pub fn wanted_beside<'a>(screens: &'a [Found], screen: &str) -> Result<Vec<&'a Found>> {
    let connected = || screens.iter().filter(|found| found.connected);
    if !connected().any(|found| same_id(&found.screen.id, screen)) {
        return Err("The selected play screen is not connected.".into());
    }
    Ok(connected()
        .filter(|found| found.screen.active || same_id(&found.screen.id, screen))
        .collect())
}

/// Flags one path to each wanted screen as active, and no other path. No two
/// screens share a source, which would make one mirror the other.
pub fn enable(paths: &mut [DISPLAYCONFIG_PATH_INFO], wanted: &[&Found]) -> Result<()> {
    let is_active = |path: &DISPLAYCONFIG_PATH_INFO| path.flags & DISPLAYCONFIG_PATH_ACTIVE != 0;
    // What is on already chooses first, so that it keeps its path.
    let mut wanted = wanted.to_vec();
    wanted.sort_by_key(|found| !found.screen.active);

    let mut used_sources = HashSet::new();
    let mut enabled = HashSet::new();
    for found in wanted {
        let mut ways: Vec<usize> = (0..paths.len())
            .filter(|index| {
                let target = &paths[*index].targetInfo;
                target.adapterId == found.adapter && target.id == found.target
            })
            .collect();
        ways.sort_by_key(|index| !is_active(&paths[*index]));
        let way = ways.into_iter().find(|index| {
            let source = &paths[*index].sourceInfo;
            let adapter = (source.adapterId.LowPart, source.adapterId.HighPart);
            used_sources.insert((adapter, source.id))
        });
        enabled.insert(way.ok_or_else(|| {
            format!(
                "Windows has no independent display path available for {}.",
                found.screen.name
            )
        })?);
    }
    for (index, path) in paths.iter_mut().enumerate() {
        path.flags = if enabled.contains(&index) {
            DISPLAYCONFIG_PATH_ACTIVE
        } else {
            0
        };
    }
    Ok(())
}

/// Whether the wanted screens are on, and no other.
pub fn are_on(screens: &[Found], wanted: &[&Found]) -> bool {
    let id = |found: &Found| found.screen.id.to_ascii_lowercase();
    let on = screens.iter().filter(|found| found.screen.active).map(id);
    on.collect::<HashSet<_>>() == wanted.iter().copied().map(id).collect()
}

pub fn active<'a>(screens: &'a [Found], id: &str) -> Option<&'a Found> {
    screens
        .iter()
        .find(|found| found.screen.active && same_id(&found.screen.id, id))
}

/// The last point of the only screen that is on.
pub fn corner(screens: &[Found]) -> Result<(i32, i32)> {
    let mut active = screens.iter().filter(|found| found.screen.active);
    let (Some(only), None) = (active.next(), active.next()) else {
        return Err(NO_PLACE.into());
    };
    let ((x, y), size) = only.position.zip(only.screen.current).ok_or(NO_PLACE)?;
    Ok((
        x + size.width.cast_signed() - 2,
        y + size.height.cast_signed() - 2,
    ))
}

const NO_PLACE: &str = "The pointer could not be parked, because the play screen was not found.";

/// The picture a screen is to have.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Goal {
    pub width: u32,
    pub height: u32,
    pub refresh_rate: u32,
    /// `None` leaves HDR as it is.
    pub hdr: Option<bool>,
}

impl Goal {
    /// The current picture with the pinned parts changed, if the screen can
    /// show that.
    pub fn pinned(screen: &Screen, current: DisplayQuality, pins: Pins) -> Result<Self> {
        if pins.hdr == Some(true) && !screen.hdr_supported {
            return Err(
                "HDR is pinned on, but the play screen does not currently report HDR support."
                    .into(),
            );
        }
        let goal = Self {
            width: pins.width.unwrap_or(current.width),
            height: pins.height.unwrap_or(current.height),
            refresh_rate: pins.rate.unwrap_or(current.refresh_rate),
            hdr: pins.hdr,
        };
        if screen.modes.iter().all(|mode| goal.needs_mode(*mode)) {
            return Err(format!(
                "The pinned play-screen mode {}x{} at {} Hz is not currently available.",
                goal.width, goal.height, goal.refresh_rate
            )
            .into());
        }
        Ok(goal)
    }

    /// Whether resolution or refresh rate differ from `current`.
    pub fn needs_mode(self, current: DisplayQuality) -> bool {
        (self.width, self.height, self.refresh_rate)
            != (current.width, current.height, current.refresh_rate)
    }

    pub fn is_met_by(self, screen: &Screen) -> bool {
        screen
            .current
            .is_some_and(|now| !self.needs_mode(now) && self.hdr.is_none_or(|hdr| hdr == now.hdr))
    }
}

/// The picture each screen had when it was last seen on before a switch.
#[derive(Default)]
pub struct Remembered(HashMap<String, Picture>);

struct Picture {
    quality: DisplayQuality,
    /// Since a switch, until the screen got it back. What the screen shows
    /// meanwhile is Windows' choice, not the user's.
    owed: bool,
}

impl Remembered {
    pub fn observe(&mut self, screens: &[Found]) {
        for Found { screen, .. } in screens {
            let id = screen.id.to_ascii_lowercase();
            if let Some(quality) = screen.current
                && self.0.get(&id).is_none_or(|known| !known.owed)
            {
                let owed = false;
                self.0.insert(id, Picture { quality, owed });
            }
        }
    }

    /// Windows has begun to change the screens.
    pub fn switched(&mut self) {
        for picture in self.0.values_mut() {
            picture.owed = true;
        }
    }

    /// Has `restore` give each screen that is on its picture back, up to the
    /// first failure.
    pub fn give_back(
        &mut self,
        screens: &[Found],
        restore: impl Fn(&Self, &Found, Goal) -> Result<()>,
    ) -> Result<()> {
        for found in screens.iter().filter(|found| found.screen.active) {
            let Some(goal) = self.goal(&found.screen) else {
                continue;
            };
            let restored = restore(self, found, goal);
            // Given up is no answer. Refused is one, or every later switch
            // would fail at the same picture.
            if !restored.as_ref().is_err_and(Error::is_given_up)
                && let Some(picture) = self.0.get_mut(&found.screen.id.to_ascii_lowercase())
            {
                picture.owed = false;
            }
            restored?;
        }
        Ok(())
    }

    /// What to give back to `screen`. `None` when it was never on before, or
    /// its present picture can't be read.
    pub fn goal(&self, screen: &Screen) -> Option<Goal> {
        screen.current?;
        let before = self.0.get(&screen.id.to_ascii_lowercase())?.quality;
        Some(Goal {
            width: before.width,
            height: before.height,
            refresh_rate: before.refresh_rate,
            hdr: screen.hdr_supported.then_some(before.hdr),
        })
    }

    pub fn is_restored(&self, screen: &Screen) -> bool {
        self.goal(screen).is_some_and(|goal| goal.is_met_by(screen))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use windows::Win32::Devices::Display::{
        DISPLAYCONFIG_PATH_SOURCE_INFO, DISPLAYCONFIG_PATH_TARGET_INFO,
    };

    const DESK: u32 = 10;
    const SIDE: u32 = 11;
    const TV: u32 = 12;

    fn quality(width: u32, height: u32, refresh_rate: u32, hdr: bool) -> DisplayQuality {
        DisplayQuality {
            width,
            height,
            refresh_rate,
            hdr,
        }
    }

    fn found(target: u32, active: bool) -> Found {
        let id = match target {
            DESK => "Desk",
            SIDE => "Side",
            _ => "TV",
        };
        let picture = quality(3840, 2160, 120, true);
        Found {
            screen: Screen {
                id: id.to_owned(),
                name: format!("{id} screen"),
                active,
                modes: vec![picture, quality(1920, 1080, 60, true)],
                current: active.then_some(picture),
                hdr_supported: true,
            },
            connected: true,
            source: [0; 32],
            adapter: LUID::default(),
            target,
            position: active.then_some((0, 0)),
        }
    }

    /// Every way from two sources to three screens, with those given in use.
    fn paths(sources: u32, active: &[(u32, u32)]) -> Vec<DISPLAYCONFIG_PATH_INFO> {
        let mut ways: Vec<(u32, u32)> = active.to_vec();
        for source in 0..sources {
            let others = [DESK, SIDE, TV].map(|target| (source, target));
            ways.extend(others.iter().filter(|way| !active.contains(way)));
        }
        ways.into_iter()
            .map(|(source, target)| DISPLAYCONFIG_PATH_INFO {
                sourceInfo: DISPLAYCONFIG_PATH_SOURCE_INFO {
                    id: source,
                    ..Default::default()
                },
                targetInfo: DISPLAYCONFIG_PATH_TARGET_INFO {
                    id: target,
                    ..Default::default()
                },
                flags: active.contains(&(source, target)).into(),
            })
            .collect()
    }

    /// The source and target of each path that is on.
    fn on(paths: &[DISPLAYCONFIG_PATH_INFO]) -> Vec<(u32, u32)> {
        let on = paths.iter().filter(|path| path.flags != 0);
        let mut on: Vec<_> = on
            .map(|path| (path.sourceInfo.id, path.targetInfo.id))
            .collect();
        on.sort_unstable_by_key(|(_, target)| *target);
        on
    }

    #[test]
    fn play_mode_leaves_only_the_play_screen_on() {
        let screens = [found(DESK, true), found(SIDE, true), found(TV, false)];
        let mut paths = paths(2, &[(0, DESK), (1, SIDE)]);
        // Windows spells the same id in different cases.
        let wanted = wanted(&screens, Mode::Play, "tv").expect("the play screen");
        enable(&mut paths, &wanted).expect("a path");
        assert_eq!(on(&paths).len(), 1);
        assert_eq!(on(&paths)[0].1, TV);
    }

    #[test]
    fn the_desktop_is_every_connected_screen_but_the_play_screen() {
        let mut unplugged = found(13, false);
        unplugged.screen.id = "Unplugged".to_owned();
        unplugged.connected = false;
        let screens = [
            found(DESK, false),
            found(SIDE, false),
            found(TV, true),
            unplugged,
        ];
        let mut paths = paths(2, &[(0, TV)]);
        let wanted = wanted(&screens, Mode::Desktop, "TV").expect("the desktop screens");
        enable(&mut paths, &wanted).expect("the paths");
        let on = on(&paths);
        assert_eq!([on[0].1, on[1].1], [DESK, SIDE]);
        assert_ne!(on[0].0, on[1].0, "one screen mirrors the other");
        assert_eq!(on.len(), 2);
    }

    #[test]
    fn the_desktop_comes_back_without_the_play_screen() {
        let mut gone = found(TV, false);
        gone.connected = false;
        for screens in [vec![found(DESK, false)], vec![gone, found(DESK, false)]] {
            let wanted = wanted(&screens, Mode::Desktop, "TV").expect("the desktop screen");
            let mut paths = paths(1, &[]);
            enable(&mut paths, &wanted).expect("a path");
            assert_eq!(on(&paths), [(0, DESK)]);
        }
    }

    #[test]
    fn a_screen_turned_on_beside_others_leaves_them_as_they_are() {
        // The play screen comes first, and could take either source.
        let screens = [found(TV, false), found(DESK, true), found(SIDE, false)];
        let mut paths = paths(2, &[(0, DESK)]);
        let wanted = wanted_beside(&screens, "TV").expect("the screens");
        enable(&mut paths, &wanted).expect("the paths");
        assert_eq!(on(&paths), [(0, DESK), (1, TV)]);
    }

    #[test]
    fn a_layout_that_is_not_possible_is_refused() {
        let error = |result: Result<Vec<&Found>>| match result {
            Ok(wanted) => enable(&mut paths(1, &[(0, TV)]), &wanted)
                .expect_err("no such layout")
                .to_string(),
            Err(error) => error.to_string(),
        };
        let mut gone = found(TV, false);
        gone.connected = false;
        for missing in [vec![found(DESK, true)], vec![found(DESK, true), gone]] {
            let expected = "The selected play screen is not connected.";
            assert_eq!(error(wanted(&missing, Mode::Play, "TV")), expected);
            assert_eq!(error(wanted_beside(&missing, "TV")), expected);
        }
        assert_eq!(
            error(wanted(&[found(TV, true)], Mode::Desktop, "TV")),
            "No desktop screen is connected besides the selected play screen."
        );
        // One source drives one screen.
        let screens = [found(DESK, false), found(SIDE, false), found(TV, true)];
        assert_eq!(
            error(wanted(&screens, Mode::Desktop, "TV")),
            "Windows has no independent display path available for Side screen."
        );
    }

    #[test]
    fn a_layout_has_settled_once_exactly_the_wanted_screens_are_on() {
        let wanted = [found(DESK, false), found(SIDE, false)];
        let wanted: Vec<&Found> = wanted.iter().collect();
        let settled = |desk, side, tv| {
            let mut screens = [found(TV, tv), found(SIDE, side), found(DESK, desk)];
            screens[1].screen.id = "SIDE".to_owned();
            are_on(&screens, &wanted)
        };
        assert!(settled(true, true, false));
        assert!(!settled(true, true, true));
        assert!(!settled(true, false, false));
        assert!(!settled(false, false, false));
    }

    #[test]
    fn a_screen_is_found_once_where_it_is_on() {
        let mut elsewhere = found(TV, false);
        elsewhere.screen.id = "tv".to_owned();
        let screens = one_per_screen(vec![
            elsewhere.clone(),
            found(DESK, true),
            found(TV, true),
            elsewhere,
        ]);
        let screens: Vec<_> = screens
            .iter()
            .map(|found| (found.target, found.screen.active))
            .collect();
        assert_eq!(screens, [(TV, true), (DESK, true)]);
    }

    #[test]
    fn a_screen_gets_the_picture_back_it_had_when_it_was_last_on() {
        let mut remembered = Remembered::default();
        assert_eq!(remembered.goal(&found(DESK, true).screen), None);
        remembered.observe(&[found(DESK, true), found(TV, false)]);
        // Switching away from the TV must not forget the desk.
        remembered.observe(&[found(DESK, false), found(TV, true)]);

        let mut desk = found(DESK, true).screen;
        desk.id = "DESK".to_owned();
        assert!(remembered.is_restored(&desk));
        for wrong in [
            quality(1920, 2160, 120, true),
            quality(3840, 1080, 120, true),
            quality(3840, 2160, 60, true),
            quality(3840, 2160, 120, false),
        ] {
            desk.current = Some(wrong);
            assert!(!remembered.is_restored(&desk));
        }
        // HDR can't be given back to a screen that has none just now.
        desk.hdr_supported = false;
        assert!(remembered.is_restored(&desk));
        desk.current = None;
        assert!(!remembered.is_restored(&desk));
    }

    /// Both desktop screens are back on, with a picture of Windows' choice.
    fn returning() -> (Remembered, [Found; 2]) {
        let mut remembered = Remembered::default();
        remembered.observe(&[found(DESK, true), found(SIDE, true), found(TV, false)]);
        remembered.switched();
        let mut back = [found(DESK, true), found(SIDE, true)];
        for found in &mut back {
            found.screen.current = Some(quality(1920, 1080, 60, false));
        }
        (remembered, back)
    }

    /// The screens whose present picture the next switch does not take for the
    /// user's.
    fn owed(remembered: &mut Remembered, screens: &[Found]) -> Vec<String> {
        remembered.observe(screens);
        let owed = screens
            .iter()
            .filter(|found| !remembered.is_restored(&found.screen));
        owed.map(|found| found.screen.id.clone()).collect()
    }

    #[test]
    fn a_picture_is_owed_until_the_screen_got_it_back_or_refused_it() {
        let done: fn() -> Result<()> = || Ok(());
        let given_up: fn() -> Result<()> = || Err(Error::given_up());
        let refused: fn() -> Result<()> = || Err("The mode is refused.".into());
        for (desk, side, still_owed) in [
            (done, done, vec![]),
            (given_up, done, vec!["Desk", "Side"]),
            (done, given_up, vec!["Side"]),
            (refused, done, vec!["Side"]),
            (done, refused, vec![]),
        ] {
            let (mut remembered, back) = returning();
            let restored = remembered.give_back(&back, |_, found, goal| {
                assert_eq!((goal.width, goal.hdr), (3840, Some(true)));
                if found.target == DESK { desk() } else { side() }
            });
            assert_eq!(restored.is_ok(), desk().is_ok() && side().is_ok());
            assert_eq!(owed(&mut remembered, &back), still_owed);
        }
    }

    #[test]
    fn a_picture_is_owed_while_its_screen_was_not_ready_for_it() {
        // The layout never settled, or that was not waited for.
        let (mut remembered, mut back) = returning();
        assert_eq!(owed(&mut remembered, &back), ["Desk", "Side"]);

        // Windows can't tell the picture the screen has, so none is given.
        let current = back[0].screen.current.take();
        remembered
            .give_back(&back, |_, _, _| Ok(()))
            .expect("the other screen's");
        back[0].screen.current = current;
        assert_eq!(owed(&mut remembered, &back), ["Desk"]);
    }

    #[test]
    fn a_screen_seen_first_while_others_are_owed_is_remembered() {
        let (mut remembered, _) = returning();
        remembered.observe(&[found(TV, true)]);
        assert!(remembered.is_restored(&found(TV, true).screen));
    }

    #[test]
    fn pins_change_only_what_they_name() {
        let screen = found(TV, true).screen;
        let current = quality(3840, 2160, 60, false);
        let pins = Pins {
            rate: Some(120),
            ..Default::default()
        };
        let goal = Goal::pinned(&screen, current, pins).expect("an offered mode");
        assert!(goal.needs_mode(current));
        let has = |quality| {
            goal.is_met_by(&Screen {
                current: Some(quality),
                ..screen.clone()
            })
        };
        assert!(has(quality(3840, 2160, 120, true)));
        assert!(has(quality(3840, 2160, 120, false)));
        assert!(!has(current));
    }

    #[test]
    fn hdr_alone_needs_no_other_mode() {
        let screen = found(TV, true).screen;
        let current = screen.current.expect("a picture");
        let pins = Pins {
            hdr: Some(false),
            ..Default::default()
        };
        let goal = Goal::pinned(&screen, current, pins).expect("an offered mode");
        assert!(!goal.needs_mode(current));
        assert!(!goal.is_met_by(&screen));
    }

    #[test]
    fn a_picture_the_screen_does_not_offer_is_refused() {
        let mut screen = found(TV, true).screen;
        let current = screen.current.expect("a picture");
        let refused = |screen: &Screen, pins| {
            Goal::pinned(screen, current, pins)
                .expect_err("not offered")
                .to_string()
        };
        // Each is offered, but not together.
        let pins = Pins {
            width: Some(1920),
            height: Some(1080),
            ..Default::default()
        };
        assert_eq!(
            refused(&screen, pins),
            "The pinned play-screen mode 1920x1080 at 120 Hz is not currently available."
        );
        screen.hdr_supported = false;
        let pins = Pins {
            hdr: Some(true),
            ..Default::default()
        };
        assert_eq!(
            refused(&screen, pins),
            "HDR is pinned on, but the play screen does not currently report HDR support."
        );
    }

    #[test]
    fn the_pointer_goes_to_the_corner_of_the_only_screen() {
        let mut tv = found(TV, true);
        tv.position = Some((-3840, 100));
        let screens = [found(DESK, false), tv];
        assert_eq!(corner(&screens).expect("a corner"), (-2, 2258));
        assert!(corner(&[found(DESK, true), found(TV, true)]).is_err());
        assert!(corner(&[found(DESK, false)]).is_err());
    }
}
