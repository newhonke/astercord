//! Explicit, local display features only. Neither a new catalog entry nor a
//! setting name in an export grants permission to copy data into the host.
use serde_json::Value;
use toml_edit::{Item, value};

#[derive(Clone, Copy)]
pub enum Rule {
    Bool,
    Color,
    Range(i64, i64),
    Decimal(f64, f64),
    Choice(&'static [&'static str]),
    Timer,
    Flags(&'static str, &'static str),
}

use Rule::*;

impl Rule {
    pub fn parse(self, v: &Value) -> Option<Item> {
        Some(match self {
            Bool => value(v.as_bool()?),
            Color => {
                let rgb = v.as_str()?;
                let hex = rgb.strip_prefix('#').unwrap_or(rgb);
                if hex.len() != 6 || !hex.bytes().all(|b| b.is_ascii_hexdigit()) {
                    return None;
                }
                value(hex)
            }
            Range(lo, hi) => value(v.as_i64().filter(|n| (lo..=hi).contains(n))?),
            Decimal(lo, hi) => value(v.as_f64().filter(|n| n.is_finite() && (lo..=hi).contains(n))?),
            Choice(choices) => value(v.as_str().filter(|s| choices.contains(s))?),
            Timer => value(match v.as_str()? {
                "stopwatch" => 0_i64,
                "human" => 1,
                _ => return None,
            }),
            Flags(first, second) => value(match v.as_i64()? {
                1 => first,
                2 => second,
                3 => "both",
                _ => return None,
            }),
        })
    }
}

type Plugin = (&'static str, &'static str, &'static [(&'static str, Rule)]);

// Vencord ID, PhoeCord ID, portable settings (phoecord-plugins/src/settings.rs).
// Exclude free text, URLs, identifiers, history, blocking overrides and actions.
pub const ALLOW: &[Plugin] = &[
    ("AlwaysExpandRoles", "always_expand_roles", &[]),
    ("BetterRoleDot", "better_role_dot", &[("bothStyles", Bool)]),
    ("BetterSettings", "better_settings", &[("disableFade", Bool)]),
    ("CallTimer", "call_timer", &[("format", Timer)]),
    ("CharacterCounter", "character_counter", &[("colorEffects", Bool)]),
    ("ClientTheme", "client_theme", &[("color", Color)]),
    ("ColorSighted", "color_sighted", &[]),
    ("DontRoundMyTimestamps", "dont_round_my_timestamps", &[]),
    ("ForceOwnerCrown", "force_owner_crown", &[]),
    ("ImageZoom", "image_zoom", &[
        ("saveZoomValues", Bool), ("invertScroll", Bool),
        ("nearestNeighbour", Bool), ("square", Bool),
        ("zoom", Decimal(1., 50.)), ("size", Decimal(50., 1000.)),
        ("zoomSpeed", Decimal(0.1, 5.)),
    ]),
    ("MemberCount", "member_count", &[]),
    ("MoreQuickReactions", "more_quick_reactions", &[("reactionCount", Range(1, 20))]),
    ("NoF1", "no_f1", &[]),
    ("NoMosaic", "no_mosaic", &[("inlineVideo", Bool)]),
    ("NoPendingCount", "no_pending_count", &[("hideFriendRequestsCount", Bool)]),
    ("NoTypingAnimation", "no_typing_animation", &[]),
    ("oneko", "oneko", &[]),
    ("PermissionsViewer", "permissions_viewer", &[("permissionsSortOrder", Range(0, 1))]),
    ("PlainFolderIcon", "plain_folder_icon", &[]),
    ("PlatformIndicators", "platform_indicators", &[]),
    ("PreviewMessage", "preview_message", &[]),
    ("ReplyTimestamp", "reply_timestamp", &[]),
    ("RoleColorEverywhere", "role_color_everywhere", &[
        ("chatMentions", Bool),
        ("memberList", Bool),
        ("voiceUsers", Bool),
        ("reactorsList", Bool),
        ("pollResults", Bool),
        ("colorChatMessages", Bool),
        ("messageSaturation", Range(0, 100)),
    ]),
    ("ServerListIndicators", "server_list_indicators", &[("mode", Flags("servers", "friends"))]),
    ("ShikiCodeblocks", "shiki_codeblocks", &[
        ("tryDiscordHighlighter", Choice(&["NEVER", "SECONDARY", "PRIMARY", "ALWAYS"])),
        ("useDevIcon", Choice(&["DISABLED", "GREYSCALE", "COLOR"])),
        ("bgOpacity", Range(0, 100)),
    ]),
    ("ShowTimeoutDuration", "show_timeout_duration", &[
        ("displayStyle", Choice(&["tooltip", "ssalggnikool"])),
    ]),
    ("TypingIndicator", "typing_indicator", &[
        ("includeCurrentChannel", Bool),
        ("includeMutedChannels", Bool),
        ("indicatorMode", Flags("dots", "avatars")),
    ]),
    ("SortFriendRequests", "sort_friend_requests", &[("showDates", Bool)]),
    ("TypingTweaks", "typing_tweaks", &[
        ("showAvatars", Bool),
        ("showRoleColors", Bool),
        ("alternativeFormatting", Bool),
    ]),
    ("UnlockedAvatarZoom", "unlocked_avatar_zoom", &[("zoomMultiplier", Range(2,16))]),
    ("UserMessagesPronouns", "user_messages_pronouns", &[
        ("pronounsFormat", Choice(&["LOWERCASE", "CAPITALIZED"])),
        ("showSelf", Bool),
    ]),
    ("UserVoiceShow", "user_voice_show", &[
        ("showInUserProfileModal", Bool),
        ("showInMemberList", Bool),
        ("showInMessages", Bool),
    ]),
    ("ViewIcons", "view_icons", &[]),
    ("VoiceChatDoubleClick", "voice_chat_double_click", &[]),
];
