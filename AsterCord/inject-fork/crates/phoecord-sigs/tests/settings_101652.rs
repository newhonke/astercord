//! Offline regression against the optional, user-supplied Windows Phoenix 2.0.101652.
#![cfg(all(feature = "file", desktop_locators))]

use phoecord_sigs::{
    file::BinaryFile,
    index::{Index, Isa},
    locate::gpui,
    table::settings::Captures,
    targets::Targets,
};

#[test]
#[ignore = "set PHOECORD_101652 to Discord.exe"]
fn settings_101652() {
    let name = std::env::var("PHOECORD_101652").unwrap();
    let data = std::fs::read(&name).unwrap();
    let parsed = BinaryFile::parse(&name, &data).unwrap();
    let ix = Index::new(parsed.image(), Isa::X86_64 { win64: true });
    let gpui = gpui::gpui(&ix).unwrap();
    println!(
        "SOURCE={} label={:#x} calls={:x?}",
        phoecord_sigs::SOURCE,
        gpui.switch_label,
        ix.func(gpui.switch_label).unwrap().calls()
    );
    let t = Targets::locate(&ix);
    let a = t.layouts;
    println!(
        "settings_page={:x?} switch_row={:x?} page_byte={:?} list_call={:?} sidebar_captures={:x?}",
        t.settings_page,
        a.switch_row,
        a.settings_page_byte,
        a.sidebar_list_call,
        a.sidebar_captures
    );
    for (name, result) in &t.table {
        if name.starts_with("settings_")
            || name.starts_with("element_")
            || name.starts_with("dismiss_")
        {
            println!("{name}={result:x?}");
        }
    }
    assert_eq!(a.sidebar_push_grow_only, Ok(true));
    assert!(t.table.iter().any(|(name, rva)| {
        name == "settings_sidebar_push" && *rva == Ok(0x34f2f0)
    }));
    println!("sidebar push RVA 0x34f2f0: GrowOne, item size 0xa8, align 8");
    for key in [
        "settings_header",
        "settings_title",
        "settings_sidebar_push",
        "settings_sidebar_row",
        "settings_sidebar_row_vtable",
        "settings_sidebar_clone_weak",
        "dismiss_build",
        "dismiss_register",
    ] {
        assert!(t.table.iter().any(|(n, v)| n == key && v.is_ok()), "{key}");
    }
    assert!(
        t.table
            .iter()
            .filter(|(n, _)| n.starts_with("element_"))
            .all(|(_, v)| v.is_ok())
    );
    assert_eq!(
        a.sidebar_captures.unwrap(),
        Captures {
            len: 0x60,
            weak: 0x38,
            page: 0x58,
            counted: vec![8, 0x20, 0x28],
        }
    );
    assert!(t.table.iter().any(|(n, v)| {
        n == "settings_sidebar_clone_context"
            && v.as_ref()
                .is_err_and(|why| why.contains("inlined into the sidebar render"))
    }));
    assert_eq!(a.settings_page_byte.unwrap(), 1556);
    assert_eq!(a.sidebar_list_call.unwrap(), 1405843);
    a.switch_row.unwrap();
    t.settings_page.unwrap();
}
