use phoecord::{Event, Layer, Manifest, Node, Outcome, Plugin, host};

const ALLOWED: &[(&str,&str)] = &[
    ("CallTimer","call_timer"),
    ("MemberCount","member_count"),
    ("ImageZoom","image_zoom"),
    ("TypingTweaks","typing_tweaks"),
    ("PlatformIndicators","platform_indicators"),
    ("PlainFolderIcon","plain_folder_icon"),
    ("ServerListIndicators","server_list_indicators"),
    ("JumpToTop","jump_to_top"),
    ("BetterRoleDot","better_role_dot"),
    ("AlwaysExpandRoles","always_expand_roles"),
    ("NoTypingAnimation","no_typing_animation"),
    ("ReplyTimestamp","reply_timestamp"),
    ("ShowTimeoutDuration","show_timeout_duration"),
    ("FavoriteEmojiFirst","favorite_emoji_first"),
    ("FixCodeblockGap","fix_codeblock_gap"),
    ("PinDMs","pin_dms"),
    ("VoiceChatDoubleClick","voice_chat_double_click"),
];

struct Toolbox;
#[phoecord::plugin]
impl Plugin for Toolbox {
    fn new() -> Self { Self }
    fn manifest(&mut self) -> Manifest {
        let mut m=phoecord::manifest("aster_toolbox","AsterCord • Toolbox",
            "チャット入力欄の工具ボタンで、指定した機能を確認・切替。初期状態は確認のみ。");
        m.version="0.2.0".into();
        m.authors=vec!["AsterCord".into()];
        m.layers=vec![Layer::Ui];
        m
    }
    fn on_event(&mut self,event:Event)->Outcome {
        let Event::Ui(e)=event else {return Outcome::pass()};
        if e.name!="chat_bar_action" || e.payload.str_at(&["entry"])!=Some("aster_quick") {
            return Outcome::pass();
        }
        let selected=host::setting("target");
        let name=match selected.as_ref() {
            None=> "CallTimer",
            Some(value)=>value.str_at(&[]).unwrap_or(""),
        };
        let Some(&(_,id))=ALLOWED.iter().find(|(key,_)| *key==name) else {
            let _=host::notify("AsterCord","設定から対象を選び直してください");
            return Outcome::pass();
        };
        let toggle=host::setting("toggle").is_some_and(|v|matches!(v.at(&[]),Some(Node::Bool(true))));
        let body=match host::plugin_enabled(id) {
            Ok(Some(on)) if toggle=>match host::set_plugin_enabled(id,!on) {
                Ok(()) if on=>"オフに設定しました。反映に時間がかかる場合があります。",
                Ok(())=>"オンに設定しました。反映に時間がかかる場合があります。",
                Err(_)=>"変更できませんでした。設定画面を確認してください。",
            },
            Ok(Some(true))=>"現在の設定はオンです",
            Ok(Some(false))=>"現在の設定はオフです",
            _=>"この環境では状態を取得できません",
        };
        let _=host::notify(name,body);
        Outcome::pass()
    }
}
