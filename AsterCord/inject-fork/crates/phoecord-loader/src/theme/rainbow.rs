//! Stateless palette sampling. No timer, I/O or mutation of the source theme.
use super::{Hsla, Problem};
use std::time::Duration;

#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Rainbow {
    speed: u16,
    fps: u8,
    wave: bool,
}

impl Rainbow {
    pub(super) fn parse(value: Option<&toml::Value>, problems: &mut Vec<Problem>) -> Option<Self> {
        let value = value?;
        let mut reject = |key: &str, reason: &str| {
            problems.push(Problem { key: key.into(), reason: reason.into() });
            None
        };
        let Some(table) = value.as_table() else {
            return reject("rainbow", "expected a table");
        };
        let mut enabled = false;
        let mut result = Self { speed: 45, fps: 15, wave: true };
        for (key, value) in table {
            match (key.as_str(), value) {
                ("enabled", toml::Value::Boolean(v)) => enabled = *v,
                ("wave", toml::Value::Boolean(v)) => result.wave = *v,
                ("speed", toml::Value::Integer(v @ 1..=120)) => result.speed = *v as u16,
                ("fps", toml::Value::Integer(v @ 10..=20)) => result.fps = *v as u8,
                _ => return reject(&format!("rainbow.{key}"),
                    "expected enabled/wave boolean, speed 1..120 or fps 10..20 (integers)"),
            }
        }
        enabled.then_some(result)
    }

    pub fn speed(self) -> u16 {
        self.speed
    }

    pub fn fps(self) -> u8 {
        self.fps
    }

    pub fn wave(self) -> bool {
        self.wave
    }

    pub fn interval(self) -> Duration {
        Duration::from_secs_f64(1.0 / f64::from(self.fps))
    }

    /// Resolve once per frame. Unlisted tokens retain their semantic colours.
    pub fn frame(self, elapsed: Duration) -> Frame {
        let seconds = (elapsed.as_secs() % 360) as f64 + elapsed.subsec_nanos() as f64 * 1e-9;
        Frame { hue: (seconds * f64::from(self.speed) / 360.0).fract() as f32, wave: self.wave }
    }
}

pub struct Frame {
    hue: f32,
    wave: bool,
}

fn pure_hue_luminance(h: f32) -> f64 {
    let x = (h.rem_euclid(1.0) * 6.0) as f64;
    let sector = x.floor() as i32;
    let f = x - x.floor();
    let (r, g, b) = match sector {
        0 => (1.0, f, 0.0),
        1 => (1.0 - f, 1.0, 0.0),
        2 => (0.0, 1.0, f),
        3 => (0.0, 1.0 - f, 1.0),
        4 => (f, 0.0, 1.0),
        _ => (1.0, 0.0, 1.0 - f),
    };
    let lin = |c: f64| {
        if c <= 0.04045 {
            c / 12.92
        } else {
            ((c + 0.055) / 1.055).powf(2.4)
        }
    };
    (0.2126 * lin(r) + 0.7152 * lin(g) + 0.0722 * lin(b)).max(0.0722)
}

/// Picks the brightest vivid HSL lightness (at s=1.0) whose exact sRGB relative luminance stays
/// within `max_lum`, so blues/purples/magentas/reds glow intensely without hurting contrast.
fn vivid_dark_l(h: f32, max_lum: f64, max_l: f32) -> f32 {
    let y = pure_hue_luminance(h);
    let lin = (max_lum / y).clamp(0.0, 1.0);
    let srgb = if lin <= 0.0031308 {
        12.92 * lin
    } else {
        1.055 * lin.powf(1.0 / 2.4) - 0.055
    };
    (0.5 * srgb as f32).clamp(0.11, max_l)
}

impl Frame {
    pub fn color(&self, token: &str, base: Hsla) -> Hsla {
        enum Kind {
            /// Vivid glowing dark surface capped by target luminance + max lightness.
            Surface { offset: f32, max_lum: f64, max_l: f32 },
            /// Pure laser-bright neon accent/border/icon/text at fixed lightness.
            Neon { offset: f32, l: f32 },
        }
        let kind = match token {
            // Left rail, DM sidebar, title bar, header (+0°)
            "background-base-lowest"
            | "app-frame-background"
            | "tab-bar-background"
            | "background-secondary-alt"
            | "channel-background-default" => Kind::Surface {
                offset: 0.0,
                max_lum: 0.11,
                max_l: 0.44,
            },
            // Main chat background (+60°): capped to keep >= 7:1 contrast with neon text
            "background-base-lower" | "chat-background" | "chat-background-default" => {
                Kind::Surface {
                    offset: 60.0,
                    max_lum: 0.055,
                    max_l: 0.36,
                }
            }
            // Voice panel, chat input bar, cards, modals (+120°)
            "background-base-low"
            | "panel-bg"
            | "chat-input-background"
            | "channeltextarea-background"
            | "input-background-default"
            | "background-surface-high"
            | "modal-background"
            | "modal-footer-background"
            | "card-background-default"
            | "bg-surface-raised" => Kind::Surface {
                offset: 120.0,
                max_lum: 0.115,
                max_l: 0.44,
            },
            // Raised surfaces / secondary cards / secondary buttons (+150°)
            "background-surface-higher"
            | "background-surface-highest"
            | "card-secondary-background-default"
            | "control-secondary-background-default"
            | "control-secondary-background-hover"
            | "background-code" => Kind::Surface {
                offset: 150.0,
                max_lum: 0.13,
                max_l: 0.46,
            },
            // All borders / dividers (+180°): full laser neon
            "border-normal"
            | "border-subtle"
            | "border-muted"
            | "border-strong"
            | "border-focus"
            | "chat-border"
            | "input-border-default"
            | "input-border-hover"
            | "input-border-active"
            | "card-border-default" => Kind::Neon {
                offset: 180.0,
                l: 0.60,
            },
            // Icons & scrollbars (+240°): full laser neon
            "icon-default"
            | "icon-strong"
            | "icon-muted"
            | "channel-icon"
            | "interactive-icon-default"
            | "interactive-icon-hover"
            | "interactive-icon-active"
            | "input-icon-default"
            | "scrollbar-auto-thumb"
            | "scrollbar-thin-thumb"
            | "scrollbar-auto-scrollbar-color-thumb" => Kind::Neon {
                offset: 240.0,
                l: 0.72,
            },
            // Selected rows, active controls, hover highlights (+300°): full blazing RGB
            "interactive-background-selected"
            | "interactive-accent-background-selected"
            | "interactive-background-active"
            | "interactive-accent-background-active"
            | "control-primary-background-default"
            | "control-primary-background-hover" => Kind::Neon {
                offset: 300.0,
                l: 0.81,
            },
            "interactive-background-hover" | "interactive-accent-background-hover" => {
                Kind::Surface {
                    offset: 300.0,
                    max_lum: 0.18,
                    max_l: 0.48,
                }
            }
            "background-brand" | "background-accent" => Kind::Surface {
                offset: 300.0,
                max_lum: 0.14,
                max_l: 0.46,
            },
            // Text & links: luminous neon tint with high contrast
            "text-default" | "text-strong" | "input-text-default" => Kind::Neon {
                offset: 240.0,
                l: 0.94,
            },
            "text-link" | "channels-default" | "interactive-text-default" | "text-muted" => {
                Kind::Neon {
                    offset: 210.0,
                    l: 0.84,
                }
            }
            _ => return base,
        };
        match kind {
            Kind::Surface {
                offset,
                max_lum,
                max_l,
            } => {
                let h = if self.wave {
                    (self.hue + offset / 360.0).rem_euclid(1.0)
                } else {
                    self.hue.rem_euclid(1.0)
                };
                Hsla {
                    h,
                    s: 1.0,
                    l: vivid_dark_l(h, max_lum, max_l),
                    a: base.a,
                }
            }
            Kind::Neon { offset, l } => {
                let h = if self.wave {
                    (self.hue + offset / 360.0).rem_euclid(1.0)
                } else {
                    self.hue.rem_euclid(1.0)
                };
                Hsla {
                    h,
                    s: 1.0,
                    l,
                    a: base.a,
                }
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::theme::Theme;

    fn parse(text: &str) -> Option<Rainbow> {
        let (theme, problems) = Theme::from_toml(text, "test").unwrap();
        assert!(problems.is_empty(), "{problems:?}");
        theme.rainbow
    }

    #[test]
    fn opt_in_only() {
        for text in [include_str!("../../../../themes/default.toml"),
                     include_str!("../../../../themes/light.toml"),
                     include_str!("../../../../themes/high-contrast.toml"),
                     "[rainbow]\nenabled=false", "[rainbow]\nfps=15"] {
            assert!(parse(text).is_none());
        }
        for bad in ["fps=21", "fps=-1", "speed=0", "speed=nan", "wave=1", "bogus=true"] {
            let input = format!("[rainbow]\nenabled=true\n{bad}");
            let (theme, problems) = Theme::from_toml(&input, "test").unwrap();
            assert!(theme.rainbow.is_none());
            assert_eq!(problems.len(), 1);
        }
    }

    fn luminance(c: Hsla) -> f64 {
        let [r,g,b,_] = c.to_packed_rgba().to_be_bytes();
        let linear = |v: u8| {
            let x = f64::from(v) / 255.;
            if x <= 0.04045 { x / 12.92 } else { ((x + 0.055) / 1.055).powf(2.4) }
        };
        0.2126 * linear(r) + 0.7152 * linear(g) + 0.0722 * linear(b)
    }

    #[test]
    fn wave_cycle_and_contrast() {
        let shipped = include_str!("../../../../themes/gaming-dopagaki.toml");
        let (shipped_theme, shipped_problems) = Theme::from_toml(shipped, "gaming").unwrap();
        assert!(shipped_problems.is_empty(), "{shipped_problems:?}");
        assert!(
            shipped_theme.rainbow.is_none(),
            "gaming-dopagaki.toml ships with rainbow disabled by default"
        );
        let enabled_toml = shipped.replacen("enabled = false", "enabled = true", 1);
        let (theme, problems) = Theme::from_toml(&enabled_toml, "gaming").unwrap();
        assert!(problems.is_empty(), "{problems:?}");
        let rgb = theme.rainbow.unwrap();
        let original = theme.colors.clone();
        assert_eq!(rgb.interval(), Duration::from_secs_f64(1. / 15.));
        let first = rgb.frame(Duration::ZERO);
        for (i, token) in ["app-frame-background", "chat-background", "panel-bg",
                           "chat-border", "icon-default", "interactive-background-selected"]
                           .into_iter().enumerate() {
            let base = theme.colors[token];
            let c = first.color(token, base);
            assert!((c.h - i as f32 / 6.).abs() < 1e-5);
            assert_eq!(c, rgb.frame(Duration::from_secs(8)).color(token, base));
        }
        assert_eq!(rgb.frame(Duration::from_secs(2)).hue, 0.25);
        for i in 0..120 {
            let frame = rgb.frame(rgb.interval() * i);
            let lum = |key: &str| luminance(frame.color(key, theme.colors[key])) + 0.05;
            assert!(lum("text-default") / lum("chat-background") >= 7.);
            assert!(lum("input-text-default") / lum("chat-input-background") >= 4.5);
            assert!(lum("interactive-background-active") / lum("interactive-text-active") >= 4.5);
            assert_eq!(frame.color("status-online", theme.colors["status-online"]), theme.colors["status-online"]);
        }
        assert_eq!(theme.colors, original);
        let flat = parse("[rainbow]\nenabled=true\nwave=false").unwrap().frame(Duration::ZERO);
        assert_eq!(flat.color("panel-bg", original["panel-bg"]).h, 0.);
    }
}
