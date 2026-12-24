//! Pieces the popup and Settings are built from, drawn with the values of a
//! [`Look`].

use super::theme::Look;
use crate::{
    protocol::{Check, CheckState, Severity, StatusLine},
    station::Station,
};
use cpui::{Color, IconName, Style, Theme, Ui};

/// A card: the card fill, a hairline stroke, and no shadow.
#[must_use]
pub fn card(look: &Look, theme: &Theme) -> Style {
    let palette = look.palette(theme);
    Style::column()
        .w_fill()
        .bg(palette.card)
        .border(1, palette.card_stroke)
        .rounded(look.radius.card)
}

/// A hairline between the rows of a card.
pub fn divider(ui: &mut Ui<'_>, look: &Look) {
    let color = look.palette(&ui.theme()).divider;
    ui.container(Style::row().w_fill().h(1).bg(color))
        .children(|_| {});
}

/// A group heading above cards, in body-strong.
pub fn section_heading(ui: &mut Ui<'_>, look: &Look, text: &str) {
    ui.row()
        .w_fill()
        .pt(look.space.m)
        .pb(look.space.xs)
        .children(|ui| {
            ui.text(text).font_semibold();
        });
}

/// An icon in a fixed square, so the text beside it lines up from row to row.
pub fn icon_slot(ui: &mut Ui<'_>, look: &Look, icon: IconName, size: f32, color: Color) {
    let slot = size + look.space.xs;
    ui.row().size(slot, slot).center().children(|ui| {
        ui.icon(icon).size(size).text_color(color);
    });
}

/// An error bar: a tinted strip with an icon, a bold title, and the message
/// in the text color.
pub fn error_bar(ui: &mut Ui<'_>, look: &Look, title: &str, message: &str) {
    let palette = *look.palette(&ui.theme());
    let style = Style::row()
        .w_fill()
        .px(look.space.l)
        .py(look.space.m)
        .gap(look.space.m)
        .items_start()
        .bg(palette.critical_background)
        .border(1, palette.critical_border)
        .rounded(look.radius.control);
    ui.container(style).children(|ui| {
        ui.row().h(look.sizes.icon_large).center().children(|ui| {
            ui.icon(IconName::Error)
                .size(look.sizes.icon)
                .text_color(palette.danger);
        });
        ui.column().w_fill().gap(look.space.lines).children(|ui| {
            ui.text(title).font_semibold().w_fill();
            ui.text(message).w_fill();
        });
    });
}

/// `theme` for value controls such as text boxes, which CPUI fills with the
/// surface color.
#[must_use]
pub fn for_controls(look: &Look, theme: &Theme) -> Theme {
    Theme {
        surface: look.palette(theme).control,
        ..*theme
    }
}

/// A caption in `color` after a small icon, wrapping under itself.
pub fn caption_with_icon(ui: &mut Ui<'_>, look: &Look, icon: IconName, color: Color, text: &str) {
    ui.row()
        .w_fill()
        .gap(look.space.xs + look.space.lines)
        .items_start()
        .children(|ui| {
            let line = Look::around_text(
                &ui.theme(),
                look.text.caption + look.space.xs + look.space.lines,
                look.text.caption,
            );
            ui.row().h(line).center().children(|ui| {
                ui.icon(icon).size(look.sizes.icon_small).text_color(color);
            });
            ui.text(text)
                .text_size(look.text.caption)
                .text_color(color)
                .w_fill();
        });
}

/// The text under a row's title.
#[derive(Clone, Copy, Debug)]
pub enum Below<'t> {
    Nothing,
    Caption(&'t str),
    Good(&'t str),
    Warning(&'t str),
    Error(&'t str),
}

impl<'t> Below<'t> {
    /// The outcome of `check`, or `otherwise` while it has none.
    #[must_use]
    pub fn check(check: &'t Check, otherwise: Self) -> Self {
        match check.state {
            CheckState::Idle => otherwise,
            CheckState::Running => Self::Caption(&check.text),
            CheckState::Ok => Self::Good(&check.text),
            CheckState::Failed => Self::Error(&check.text),
        }
    }
}

/// A card with rows, separated by the caller's [`divider`]s.
pub fn card_of<R>(ui: &mut Ui<'_>, look: &Look, f: impl FnOnce(&mut Ui<'_>) -> R) -> R {
    let style = card(look, &ui.theme());
    ui.container(style).children(f)
}

/// A row of a card: a title with text below it, and the controls at its end.
pub fn row<R>(
    ui: &mut Ui<'_>,
    look: &Look,
    title: &str,
    below: Below<'_>,
    controls: impl FnOnce(&mut Ui<'_>) -> R,
) -> R {
    let palette = *look.palette(&ui.theme());
    ui.row()
        .w_fill()
        .min_h(look.sizes.settings_row)
        .px(look.space.l)
        .py(look.space.m)
        .gap(look.space.l)
        .children(|ui| {
            ui.column().w_fill().gap(look.space.lines).children(|ui| {
                ui.text(title).w_fill();
                let (icon, color, text) = match below {
                    Below::Nothing => return,
                    Below::Caption(text) => return caption(ui, look, text),
                    Below::Good(text) => (IconName::Success, palette.success, text),
                    Below::Warning(text) => (IconName::Warning, palette.warning, text),
                    Below::Error(text) => (IconName::Error, palette.danger, text),
                };
                caption_with_icon(ui, look, icon, color, text);
            });
            ui.row().gap(look.space.s).children(controls)
        })
}

/// Small secondary text.
pub fn caption(ui: &mut Ui<'_>, look: &Look, text: &str) {
    let secondary = look.palette(&ui.theme()).text_secondary;
    ui.text(text)
        .text_size(look.text.caption)
        .text_color(secondary)
        .w_fill();
}

/// A switch with its state in words, as Windows shows them. `name` is what
/// assistive technology reads. Returns the new state when the user changes it.
pub fn switch(ui: &mut Ui<'_>, look: &Look, name: &str, on: bool, enabled: bool) -> Option<bool> {
    let palette = *look.palette(&ui.theme());
    let (foreground, secondary) = (palette.foreground, palette.text_secondary);
    ui.row().gap(look.space.m).children(|ui| {
        ui.text(if on { "On" } else { "Off" })
            .text_color(if enabled { foreground } else { secondary });
        let mut value = on;
        ui.switch(&mut value, "")
            .aria_label(name)
            .disabled(!enabled)
            .changed()
            .then_some(value)
    })
}

/// What is wrong now, if anything.
pub fn trouble(ui: &mut Ui<'_>, look: &Look, station: &Station) {
    if let Some(trouble) = station.trouble() {
        error_bar(ui, look, trouble.title, &trouble.text);
    }
}

/// One line per part of the station: an icon for how it is, its name, and
/// its state in words.
pub fn status_lines(ui: &mut Ui<'_>, look: &Look, lines: &[StatusLine]) {
    let palette = *look.palette(&ui.theme());
    for line in lines {
        let (icon, color) = match line.severity {
            Severity::Ok => (IconName::Success, palette.success),
            Severity::Attention => (IconName::Warning, palette.warning),
            Severity::Problem => (IconName::Error, palette.danger),
            Severity::NotApplicable => (IconName::Info, palette.text_secondary),
        };
        ui.row()
            .w_fill()
            .gap(look.space.s)
            .items_start()
            .children(|ui| {
                icon_slot(ui, look, icon, look.sizes.icon, color);
                ui.text(&line.name).w(look.sizes.status_name);
                ui.text(&line.text)
                    .text_color(palette.text_secondary)
                    .w_fill();
            });
    }
}
