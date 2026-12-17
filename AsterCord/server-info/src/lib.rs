#[path = "../../aster-tools/src/date.rs"]
mod date;

use phoecord::{Event, Layer, Manifest, Node, Outcome, Plugin, UiEvent, host};

struct ServerInfo;

#[phoecord::plugin]
impl Plugin for ServerInfo {
    fn new() -> Self {
        Self
    }

    fn manifest(&mut self) -> Manifest {
        let mut m = phoecord::manifest(
            "aster_server_info",
            "AsterCord • サーバー情報",
            "サーバーやチャンネルを右クリックして、サーバーID・作成日時・確認できた絵文字数を端末に通知します。",
        );
        m.version = env!("CARGO_PKG_VERSION").into();
        m.authors = vec!["AsterCord".into()];
        m.vencord = Some("ServerInfo".into());
        m.layers = vec![Layer::Ui];
        m
    }

    fn on_event(&mut self, event: Event) -> Outcome {
        let Event::Ui(ui) = event else {
            return Outcome::pass();
        };
        let guild = match (ui.name.as_str(), ui.payload.str_at(&["entry"])) {
            ("server_menu_action", Some("aster_server_info")) => ui.payload.id_at(&["guild_id"]),
            ("channel_menu_action", Some("aster_channel_server_info")) => channel_guild(&ui),
            _ => return Outcome::pass(),
        };
        let body = guild.and_then(summary).unwrap_or_else(|| {
            "サーバーを特定できません。サーバーのアイコンからお試しください。".into()
        });
        if host::notify("サーバー情報", &body).is_err() {
            host::log("AsterCord ServerInfo: notification unavailable");
        }
        Outcome::pass()
    }
}

fn channel_guild(ui: &UiEvent) -> Option<u64> {
    let channel = ui.payload.id_at(&["channel_id"]).filter(|&id| id != 0)?;
    ui.payload
        .id_at(&["guild_id"])
        .or_else(|| host::channel_guild(channel).ok().flatten())
}

fn summary(guild: u64) -> Option<String> {
    let utc = host::setting("zone").is_some_and(|s| s.str_at(&[]) == Some("UTC"));
    let created = date::stamp(guild, utc)?;
    let show_id = host::setting("show_id")
        .is_none_or(|s| matches!(s.at(&[]), Some(Node::Bool(true))));
    let id = if show_id { format!("ID {guild}\n") } else { String::new() };
    // An empty snapshot can also mean that the host has not cached this guild yet.
    let emojis = match host::guild_emojis(guild) {
        Ok(ids) if ids.is_empty() => "0件または未取得".to_owned(),
        Ok(ids) => format!("{}件", ids.len()),
        Err(_) => "取得できません".to_owned(),
    };
    Some(format!("{id}作成日時 {created}\nカスタム絵文字（端末で確認） {emojis}"))
}
