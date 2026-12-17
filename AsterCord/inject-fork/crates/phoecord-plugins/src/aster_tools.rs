//! AsterCord. Only explicit UI actions. No gateway, REST, message body or user data store.
use phoecord_core::{Event, EventKind, Host, Layer, Manifest, MenuEntry, MenuKind, Modal,
    ModalButton, ModalItem, Plugin, UiEvent, Verdict};
#[path = "aster_date.rs"]
mod date;
pub mod index {
    include!("aster_index.rs");
}

pub struct Aster(Manifest);
impl Default for Aster {
    fn default() -> Self {
        let mut m = Manifest::new("aster_tools","AsterCord","0.1.0",
            "旧設定と移植状況を入力欄の情報ボタンから確認。右クリックで作成日時を表示。");
        m.layers = vec![Layer::Ui];
        m.authors = vec!["AsterCord".into()];
        m.menu = vec![
            MenuEntry::new("aster_catalog","aster-catalog").in_menu(MenuKind::ChatBar).with_icon("CircleInformation"),
            MenuEntry::new("aster_message","aster-message").in_menu(MenuKind::Message).with_icon("Clock"),
            MenuEntry::new("aster_channel","aster-channel").in_menu(MenuKind::Channel).with_icon("Clock"),
            MenuEntry::new("aster_user","aster-user").in_menu(MenuKind::User).with_icon("Clock"),
            MenuEntry::new("aster_server","aster-server").in_menu(MenuKind::Server).with_icon("Clock"),
        ];
        Self(m)
    }
}

const PAGE: usize = 8;
fn catalog(host: &dyn Host, view: &str, page: usize) -> Option<Modal> {
    let title = match view { "old"=>"旧設定", "all"=>"すべて", "gap"=>"未対応", _=>return None };
    let rows: Vec<_> = index::ROWS.iter().filter(|r| match view {
        "old"=>r.3, "gap"=>r.2=="未対応", _=>true,
    }).collect();
    let pages = rows.len().div_ceil(PAGE).max(1);
    if page >= pages { return None; }
    let mut m = Modal::new("aster_list",format!("AsterCord  /  {title}   {}件   {} / {pages}", rows.len(),page+1))
        .with(ModalItem::Muted("オン・オフは現在の設定です。変更は「設定 → プラグイン」で機能名を検索。".into()));
    if rows.is_empty() { m = m.text("旧設定の情報がありません。「すべて」から探せます。"); }
    for &&(name,id,status,old) in rows.iter().skip(page*PAGE).take(PAGE) {
        let state = if id.is_empty() { "" } else {
            match host.plugin_enabled(id) {
                Some(true) => "  •  オン", Some(false)=>"  •  オフ", None=>"  •  状態不明"
            }
        };
        let mark = if old && view!="old" { "旧  " } else { "" };
        m = m.text(format!("{mark}{name}    {status}{state}"));
    }
    for (key,label) in [("old","旧設定"),("all","すべて"),("gap","未対応")] {
        if key!=view { m=m.button(ModalButton::new(format!("{key}_0"),label).keep_open()); }
    }
    if page>0 {m=m.button(ModalButton::new(format!("{view}_{}",page-1),"前へ").keep_open());}
    if page+1<pages {m=m.button(ModalButton::new(format!("{view}_{}",page+1),"次へ").keep_open());}
    Some(m.button(ModalButton::new("close","閉じる")))
}

fn created(title:&str,id:u64)->Modal {
    let mut m=Modal::new("aster_stamp",title);
    if let (Some(jst),Some(utc))=(date::stamp(id,false),date::stamp(id,true)) {
        m=m.text(jst).with(ModalItem::Muted(utc)).with(ModalItem::Muted(format!("ID  {id}")));
    } else {m=m.text("この項目の日時を取得できません");}
    m.button(ModalButton::new("close","閉じる"))
}

impl Plugin for Aster {
    fn manifest(&self)->&Manifest { &self.0 }
    fn wants(&self, event:&EventKind)->bool {
        matches!(event,EventKind::Ui{name} if matches!(*name,"chat_bar_action"|"modal_action"|
            "server_menu_action"|"user_menu_action"|"channel_menu_action"|"menu_action"))
    }
    fn on_event(&self,host:&mut dyn Host,event:Event<'_>)->Verdict {
        let Event::Ui(ui)=event else {return Verdict::Pass};
        let modal=match ui {
            UiEvent::ChatBarAction{entry:"aster_catalog"}=>catalog(host,"old",0),
            UiEvent::ModalAction{modal:"aster_list",action}=>action.split_once('_')
                .and_then(|(key,n)|catalog(host,key,n.parse().ok()?)),
            UiEvent::ServerMenuAction{entry:"aster_server",guild_id}=>Some(created("サーバーの作成日時",guild_id)),
            UiEvent::UserMenuAction{entry:"aster_user",user_id,..}=>Some(created("アカウントの作成日時",user_id)),
            UiEvent::ChannelMenuAction{entry:"aster_channel",channel_id,..}=>Some(created("チャンネルの作成日時",channel_id)),
            UiEvent::MenuAction{entry:"aster_message",message_id,..}=>Some(created("メッセージの送信日時",message_id)),
            _=>None,
        };
        if let Some(m)=modal && host.open_modal(m).is_err() {
            host.notify("AsterCord","この環境では画面内に表示できません。");
        }
        Verdict::Pass
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::testutil::Rec;
    #[test]
    fn menus_and_filter_pages_are_bounded() {
        let mut h=Rec { draws_modals:true,..Default::default() };
        let p=Aster::default();
        for e in [UiEvent::ChatBarAction{entry:"aster_catalog"},UiEvent::ServerMenuAction{entry:"aster_server",guild_id:175928847299117063},
            UiEvent::MenuAction{entry:"aster_message",message_id:0,channel_id:1},
            UiEvent::UserMenuAction{entry:"aster_user",user_id:9,guild_id:None,channel_id:None},
            UiEvent::ChannelMenuAction{entry:"aster_channel",channel_id:4,guild_id:None},
            UiEvent::ModalAction{modal:"aster_list",action:"all_1"}] {
            p.on_event(&mut h,Event::Ui(e));
        }
        assert_eq!(h.modals.len(),6);
        assert!(h.notes.is_empty());
        assert!(catalog(&h,"all",usize::MAX).is_none());
        assert!(catalog(&h,"invalid",0).is_none());
        for mode in ["old","all","gap"] {
            for i in 0..=index::ROWS.len().div_ceil(PAGE) {
                if let Some(m)=catalog(&h,mode,i){m.check().unwrap();}
            }
        }
        assert_eq!(index::ROWS.len(),188);
        let ids:Vec<_>=crate::builtin().iter().map(|p|p.manifest().id.clone()).collect();
        for &(_,id,_,_) in index::ROWS {
            assert!(id.is_empty() || ids.iter().any(|x|x==id),"{id}");
        }
    }
    #[test]
    fn no_unrelated_action_or_automatic_send() {
        let p=Aster::default();
        let mut h=Rec::default();
        p.on_event(&mut h,Event::Ui(UiEvent::ModalAction{modal:"other",action:"all_0"}));
        assert!(h.notes.is_empty());
        p.on_event(&mut h,Event::Ui(UiEvent::ChatBarAction{entry:"aster_catalog"}));
        assert_eq!(h.notes.len(),1);
        assert!(h.written.is_empty() && h.kv.is_empty());
    }
}
