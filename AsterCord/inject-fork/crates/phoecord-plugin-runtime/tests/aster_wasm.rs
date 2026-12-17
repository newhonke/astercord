use phoecord_core::UiEvent;
use phoecord_plugin_runtime::{Chain,NullHost,package::PackageSet,wasm::WasmRuntime};

#[test]
#[ignore = "Build the standalone AsterCord WASM package first and run explicitly with --ignored"]
fn load_package_and_use_real_wit_guest() {
    let path=std::path::Path::new(env!("CARGO_MANIFEST_DIR")).join("../../../dist/plugins");
    let chain=Chain::default();
    let mut set=PackageSet::new(WasmRuntime::new().unwrap(),path);
    let logs=set.sync(&chain);
    assert_eq!(chain.ids(),vec!["aster_tools"],"{logs:?}");
    let mut h=NullHost::default();
    let id=175928847299117063;
    for e in [UiEvent::ServerMenuAction{entry:"aster_server",guild_id:id},
        UiEvent::MenuAction{entry:"aster_message",message_id:id,channel_id:1},
        UiEvent::UserMenuAction{entry:"aster_user",user_id:id,guild_id:None,channel_id:None},
        UiEvent::ChannelMenuAction{entry:"aster_channel",channel_id:id,guild_id:None}] {
        chain.ui_to(&mut h,"aster_tools",e).unwrap();
    }
    chain.ui_to(&mut h,"aster_tools",UiEvent::ServerMenuAction{entry:"other",guild_id:id}).unwrap();
    assert_eq!(h.logs.iter().filter(|s|s.contains("2016/04/30  20:18:25 JST")).count(),4,"{:?}",h.logs);
    assert!(h.dispatched.is_empty() && h.data.is_empty());
    chain.set_enabled(Vec::new());
    let before=h.logs.len();
    chain.ui_to(&mut h,"aster_tools",UiEvent::ServerMenuAction{entry:"aster_server",guild_id:id});
    assert_eq!(h.logs.len(),before);
}
