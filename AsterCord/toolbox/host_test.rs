use phoecord_core::{UiEvent,Host,ChainHost,Val};
use phoecord_plugin_runtime::{Chain,NullHost,package::PackageSet,wasm::WasmRuntime};

#[derive(Default)]
struct TestHost { h:NullHost, toggle:bool, target:Option<String> }
impl Host for TestHost {
    fn setting(&self,k:&str)->Option<Val> {
        match k {
            "target"=>self.target.clone().map(Val::Str),
            "toggle"=>Some(Val::Bool(self.toggle)),
            _=>None
        }
    }
    fn kv_get(&self,_:&str)->Option<Val>{None}
    fn kv_set(&mut self,_:&str,_:Val){panic!("storage")}
    fn self_id(&self)->Option<u64>{None}
    fn notify(&mut self,t:&str,b:&str){ self.h.notify(t,b) }
    fn log(&mut self,s:&str){ self.h.log(s) }
    fn guild_emojis(&self,_:u64)->Vec<u64>{unreachable!()}
    fn channel_guild(&self,_:u64)->Option<u64>{unreachable!()}
    fn emit_send(&mut self,_:i64,_:Val){panic!("send")}
    fn plugin_enabled(&self,id:&str)->Option<bool>{self.h.plugin_enabled(id)}
    fn set_plugin_enabled(&mut self,id:&str,v:bool)->Result<(),String>{self.h.set_plugin_enabled(id,v)}
}
impl ChainHost for TestHost {}
#[test]
fn quick_switch_validates_target_and_intent() {
    let path=std::path::Path::new(env!("CARGO_MANIFEST_DIR")).join("../../../release02/packages");
    let chain=Chain::default();
    let mut set=PackageSet::new(WasmRuntime::new().unwrap(),path);
    let logs=set.sync(&chain);
    assert!(chain.ids().iter().any(|s|s=="aster_toolbox"),"{logs:?}");
    let mut h=TestHost::default();
    h.h.plugins.insert("call_timer".into(),false);
    h.h.plugins.insert("message_logger".into(),false);
    let click=|h:&mut TestHost,entry:&str|{chain.ui_to(h,"aster_toolbox",UiEvent::ChatBarAction{entry}).unwrap();};
    click(&mut h,"aster_quick");
    assert_eq!(h.plugin_enabled("call_timer"),Some(false));
    assert!(h.h.logs.iter().any(|s|s.contains("オフ")));
    h.toggle=true;
    click(&mut h,"other");
    assert_eq!(h.plugin_enabled("call_timer"),Some(false));
    click(&mut h,"aster_quick");
    assert_eq!(h.plugin_enabled("call_timer"),Some(true));
    click(&mut h,"aster_quick");
    assert_eq!(h.plugin_enabled("call_timer"),Some(false));
    h.target=Some("message_logger".into());
    click(&mut h,"aster_quick");
    assert_eq!(h.plugin_enabled("message_logger"),Some(false));
}
