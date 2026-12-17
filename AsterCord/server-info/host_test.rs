//! Copy into phoecord-plugin-runtime/tests after staging the AsterCord packages.
use phoecord_core::{ChainHost, Host, MenuKind, Plugin, UiEvent, Val};
use phoecord_plugin_runtime::{Chain, package::PackagePlugin, wasm::WasmRuntime};
use std::{cell::Cell, path::Path};

const ID: &str = "aster_server_info";
const CHANNEL_ENTRY: &str = "aster_channel_server_info";
const GUILD: u64 = 175928847299117063;
const CHANNEL: u64 = 234567890123456789;

#[derive(Default)]
struct Fixture {
    notices: Vec<String>,
    channel_reads: Cell<usize>,
    emoji_reads: Cell<usize>,
    hide_id: bool,
    utc: bool,
}

impl Host for Fixture {
    fn setting(&self, key: &str) -> Option<Val> {
        match key {
            "show_id" if self.hide_id => Some(Val::Bool(false)),
            "zone" if self.utc => Some(Val::Str("UTC".into())),
            _ => None,
        }
    }
    fn notify(&mut self, title: &str, body: &str) {
        assert_eq!(title, "サーバー情報");
        self.notices.push(body.to_owned());
    }
    fn guild_emojis(&self, guild: u64) -> Vec<u64> {
        self.emoji_reads.set(self.emoji_reads.get() + 1);
        match guild {
            GUILD => vec![100, 101, 102],
            _ => vec![],
        }
    }
    fn channel_guild(&self, channel: u64) -> Option<u64> {
        self.channel_reads.set(self.channel_reads.get() + 1);
        (channel == CHANNEL).then_some(GUILD)
    }
    fn kv_get(&self, _: &str) -> Option<Val> {
        panic!("unexpected storage read")
    }
    fn kv_set(&mut self, _: &str, _: Val) {
        panic!("unexpected storage write")
    }
    fn self_id(&self) -> Option<u64> {
        panic!("unexpected account read")
    }
    fn emit_send(&mut self, _: i64, _: Val) {
        panic!("unexpected send")
    }
    fn log(&mut self, _: &str) {
        panic!("unexpected log")
    }
}

impl ChainHost for Fixture {}

#[test]
#[ignore = "Stage the ServerInfo WASM package first, then run with --ignored"]
fn server_info_uses_only_the_selected_guild_on_demand() {
    let dir = Path::new(env!("CARGO_MANIFEST_DIR")).join("../../../release02/packages").join(ID);
    let raw = std::fs::read_to_string(dir.join("plugin.toml")).unwrap();
    let spec: toml::Table = toml::from_str(&raw).unwrap();
    let strings = |field: &str| {
        spec[field].as_array().unwrap().iter()
            .map(|x| x.as_str().unwrap().to_owned()).collect::<Vec<_>>()
    };
    assert_eq!(strings("rights"), ["guilds", "notify"]);
    assert_eq!(strings("events"), ["ui:server_menu_action", "ui:channel_menu_action"]);

    // Load only this package, even when the staging folder contains other guests.
    let plugin = PackagePlugin::load(&WasmRuntime::new().unwrap(), &dir).unwrap();
    assert!(!plugin.wants_gateway());
    let menu = &plugin.manifest().menu;
    assert!(menu.iter().any(|m| m.id == ID && m.menu == MenuKind::Server));
    assert!(menu.iter().any(|m| m.id == CHANNEL_ENTRY && m.menu == MenuKind::Channel));
    let chain = Chain::new(vec![Box::new(plugin)]);
    let mut h = Fixture::default();
    let server = |guild_id| UiEvent::ServerMenuAction { entry: ID, guild_id };
    let channel = |channel_id, guild_id| UiEvent::ChannelMenuAction {
        entry: CHANNEL_ENTRY, channel_id, guild_id,
    };

    chain.ui_to(&mut h, ID, UiEvent::ServerMenuAction {
        entry: CHANNEL_ENTRY, guild_id: GUILD,
    }).unwrap();
    assert!(h.notices.is_empty());
    assert_eq!(h.emoji_reads.get(), 0);

    chain.ui_to(&mut h, ID, server(GUILD)).unwrap();
    assert!(h.notices[0].contains("ID 175928847299117063"));
    assert!(h.notices[0].contains("2016/04/30  20:18:25 JST"));
    assert!(h.notices[0].contains("3件"));

    chain.ui_to(&mut h, ID, channel(CHANNEL, Some(GUILD + 1))).unwrap();
    assert_eq!(h.channel_reads.get(), 0);
    assert!(h.notices[1].contains("ID 175928847299117064"));
    assert!(h.notices[1].contains("0件または未取得"));

    h.hide_id = true;
    h.utc = true;
    chain.ui_to(&mut h, ID, channel(CHANNEL, None)).unwrap();
    assert_eq!(h.channel_reads.get(), 1);
    assert!(h.notices[2].contains("2016/04/30  11:18:25 UTC"));
    assert!(!h.notices[2].contains(&GUILD.to_string()));
    assert!(!h.notices[2].contains(&CHANNEL.to_string()));
    assert!(h.notices[2].contains("3件"));

    chain.ui_to(&mut h, ID, channel(CHANNEL + 1, None)).unwrap();
    chain.ui_to(&mut h, ID, server(0)).unwrap();
    assert!(h.notices[3..5].iter().all(|s| s.contains("特定できません")));
    assert_eq!(h.emoji_reads.get(), 3);
    assert_eq!(h.channel_reads.get(), 2);

    chain.ui_to(&mut h, ID, server(GUILD)).unwrap();
    assert!(h.notices[5].contains("3件"));
    chain.set_enabled(Vec::new());
    assert!(chain.ui_to(&mut h, ID, server(GUILD)).is_none());
    assert_eq!(h.notices.len(), 6);
    assert_eq!(h.emoji_reads.get(), 4);
    assert!(chain.crashed_ids().is_empty());
}
