use super::*;
use serde_json::{Value, json};
use std::collections::HashSet;

#[test]
fn lens_limits_and_voice_preferences() {
    let data=json!({"plugins":{
        "ImageZoom":{"enabled":true,"zoom":2.5,"size":25,"zoomSpeed":0.7,"square":true,"nearestNeighbour":0},
        "UnlockedAvatarZoom":{"enabled":true,"zoomMultiplier":22},
        "VoiceChatDoubleClick":{"enabled":true},
        "PinDMs":{"enabled":true,"userBasedCategoryList":{"test":"private"}}
    }}).to_string();
    let text=migrate(&data,"",true).unwrap();
    let doc=text.parse::<DocumentMut>().unwrap();
    let zoom=&doc["plugins"]["image_zoom"];
    assert_eq!(zoom["zoom"].as_float(),Some(2.5));
    assert_eq!(zoom["zoomSpeed"].as_float(),Some(0.7));
    assert_eq!(zoom["square"].as_bool(),Some(true));
    assert!(zoom.get("size").is_none() && zoom.get("nearestNeighbour").is_none());
    assert!(text.contains("voice_chat_double_click"));
    assert!(!text.contains("zoomMultiplier") && !text.contains("private"));
}

#[test]
fn every_mapping_matches_the_catalog_and_round_trips() {
    let catalog: Value = serde_json::from_str(include_str!("../../data/catalog.json")).unwrap();
    let mut source = json!({"plugins": {}});
    let mut hosts = HashSet::new();
    for &(id, host, _) in rules::ALLOW {
        assert!(hosts.insert(host));
        assert!(catalog["entries"].as_array().unwrap().iter().any(|e| {
            e["id"] == id && e["phoecordId"] == host && e["group"] == "plugin"
        }), "{id}");
        source["plugins"][id] = json!({"enabled": true});
    }
    let text = source.to_string();
    let out = migrate(&text, "", true).unwrap();
    let doc: DocumentMut = out.parse().unwrap();
    let names = migrate(&text, "", false).unwrap();
    assert_eq!(names.lines().count(), rules::ALLOW.len());
    for (name, &(id, host, _)) in names.lines().zip(rules::ALLOW) {
        assert_eq!(name, id);
        assert_eq!(doc["plugins"][host]["enabled"].as_bool(), Some(true));
    }
    assert_eq!(migrate(&text, &out, false).unwrap(), "");
    assert_eq!(migrate(&text, &out, true).unwrap(), out);
}

#[test]
fn preserves_explicit_choices_comments_and_crlf() {
    let text = json!({"plugins": {
        "CallTimer": {"enabled": true, "format": "human"},
        "ClientTheme": {"enabled": true, "color": "000000"},
        "RoleColorEverywhere": {"enabled": true, "chatMentions": true, "messageSaturation": 100}
    }}).to_string();
    let original = "\u{feff}# 既存設定\r\nlanguage = 'ja'\r\n[plugins.call_timer]\r\nenabled = false\r\n[plugins.client_theme]\r\ncolor = 'C0FFEE'\r\n[plugins.role_color_everywhere]\r\nenabled = true\r\nchatMentions = false # 手動\r\n[custom]\r\nkey = 'ok'\r\n";
    assert_eq!(migrate(&text, original, false).unwrap(), "ClientTheme\nRoleColorEverywhere\n");
    let out = migrate(&text, original, true).unwrap();
    assert!(out.starts_with("\u{feff}# 既存設定\r\nlanguage = 'ja'\r\n"));
    assert!(out.contains("chatMentions = false # 手動\r\n"));
    assert!(out.contains("[custom]\r\nkey = 'ok'\r\n"));
    assert!(!out.replace("\r\n", "").contains('\n'));
    let doc: DocumentMut = out.trim_start_matches('\u{feff}').parse().unwrap();
    let plugins = &doc["plugins"];
    assert_eq!(plugins["call_timer"]["enabled"].as_bool(), Some(false));
    assert!(plugins["call_timer"].get("format").is_none());
    assert_eq!(plugins["client_theme"]["color"].as_str(), Some("C0FFEE"));
    assert_eq!(plugins["role_color_everywhere"]["messageSaturation"].as_integer(), Some(100));
    assert_eq!(migrate(&text, &out, true).unwrap(), out);
}

#[test]
fn only_known_enabled_features_and_values_are_exported() {
    let text = json!({"plugins": {
        "Unknown\nCallTimer": {"enabled": true},
        "AlwaysTrust": {"enabled": true},
        "FakeNitro": {"enabled": true},
        "Translate": {"enabled": true},
        "MessageLogger": {"enabled": true},
        "ReadAllNotificationsButton": {"enabled": true},
        "NoTrack": {"enabled": true},
        "CallTimer": {"enabled": "true"},
        "NoF1": {"enabled": false},
        "ClientTheme": {"enabled": true, "color": "#FFFFFF\n[phoenix]"},
        "ShikiCodeblocks": {"enabled": true, "customTheme": "private", "bgOpacity": 150, "useDevIcon": "private"},
        "TypingIndicator": {"enabled": true, "includeBlockedUsers": true, "includeCurrentChannel": 1, "indicatorMode": 0},
        "MoreQuickReactions": {"enabled": true, "reactionCount": 1.5}
    }}).to_string();
    let expected = "ClientTheme\nMoreQuickReactions\nShikiCodeblocks\nTypingIndicator\n";
    assert_eq!(migrate(&text, "unrelated = 'private'\n", false).unwrap(), expected);
    let out = migrate(&text, "", true).unwrap();
    assert!(!out.contains("private"));
    let doc: DocumentMut = out.parse().unwrap();
    assert_eq!(doc.len(), 1);
    let plugins = doc["plugins"].as_table_like().unwrap();
    assert_eq!(plugins.len(), 4);
    for (_, p) in plugins.iter() {
        assert_eq!(p.as_table_like().unwrap().len(), 1);
        assert_eq!(p["enabled"].as_bool(), Some(true));
    }
}

#[test]
fn converts_only_supported_enums_and_ranges() {
    let text = json!({"plugins": {
        "CallTimer": {"enabled": true, "format": "human"},
        "ClientTheme": {"enabled": true, "color": "#ABc123"},
        "TypingIndicator": {"enabled": true, "indicatorMode": 1, "includeCurrentChannel": false},
        "ServerListIndicators": {"enabled": true, "mode": 2},
        "UserMessagesPronouns": {"enabled": true, "pronounsFormat": "LOWERCASE"},
        "MoreQuickReactions": {"enabled": true, "reactionCount": 20}
    }}).to_string();
    let doc: DocumentMut = migrate(&text, "", true).unwrap().parse().unwrap();
    let p = &doc["plugins"];
    assert_eq!(p["call_timer"]["format"].as_integer(), Some(1));
    assert_eq!(p["client_theme"]["color"].as_str(), Some("ABc123"));
    assert_eq!(p["typing_indicator"]["indicatorMode"].as_str(), Some("dots"));
    assert_eq!(p["typing_indicator"]["includeCurrentChannel"].as_bool(), Some(false));
    assert_eq!(p["server_list_indicators"]["mode"].as_str(), Some("friends"));
    assert_eq!(p["user_messages_pronouns"]["pronounsFormat"].as_str(), Some("LOWERCASE"));
    assert_eq!(p["more_quick_reactions"]["reactionCount"].as_integer(), Some(20));
}

#[test]
fn supports_inline_and_dotted_tables() {
    let source = r#"{"plugins":{"CallTimer":{"enabled":true,"format":"stopwatch"},"NoF1":{"enabled":true}}}"#;
    for original in [
        "plugins = { call_timer = { enabled = true } }",
        "plugins.call_timer.enabled = true",
        "[plugins]\ncall_timer = {enabled = true}",
    ] {
        let result = migrate(source, original, true).unwrap();
        let doc: DocumentMut = result.parse().unwrap();
        assert_eq!(doc["plugins"]["call_timer"]["format"].as_integer(), Some(0));
        assert_eq!(doc["plugins"]["no_f1"]["enabled"].as_bool(), Some(true));
    }
}

#[test]
fn no_change_returns_identical_input() {
    let original = "# 最後に改行なし";
    assert_eq!(migrate("\u{feff}{\"plugins\":{}}", original, true).unwrap(), original);
}

#[test]
fn malformed_input_fails_without_echoing_data() {
    for bad in ["private", "{}", r#"{"plugins":["private"]}"#] {
        assert!(!migrate(bad, "", false).unwrap_err().contains("private"));
    }
    let source = r#"{"plugins":{"CallTimer":{"enabled":true}}}"#;
    for bad in ["[private", "plugins='private'", "[plugins]\ncall_timer='private'",
                "[plugins.call_timer]\nenabled='private'"] {
        assert_eq!(migrate(source, bad, true).unwrap_err(), INVALID);
    }
}
