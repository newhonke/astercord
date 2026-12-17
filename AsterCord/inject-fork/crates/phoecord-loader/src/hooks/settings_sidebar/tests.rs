use super::stand_in::{self, List};
use super::*;
use std::sync::Mutex;

#[test]
fn grow_one_uses_spare_capacity_without_growing() {
    unsafe extern "C-unwind" fn unexpected(_: usize) {
        panic!("must not grow with spare capacity");
    }
    let mut items = [stand_in::Item([0x77; ITEM_LEN]); 3];
    let mut header = [3usize, items.as_mut_ptr() as usize, 1];
    let bytes = std::array::from_fn(|i| i as u8);
    // SAFETY: three aligned slots, with exactly one initialized client row.
    unsafe {
        Push::GrowOne(unexpected)
            .append(header.as_mut_ptr() as usize, || Item(bytes))
            .unwrap();
    }
    assert_eq!(header[2], 2);
    assert_eq!(items[0].0, [0x77; ITEM_LEN]);
    assert_eq!(items[1].0, bytes);
    assert_eq!(items[2].0, [0x77; ITEM_LEN]);
}

#[test]
fn grow_one_moves_to_new_storage_and_preserves_the_old_row() {
    // The spare buffer belongs to the test, outside the three-word Vec header.
    unsafe extern "C-unwind" fn grow(list: usize) {
        // SAFETY: the test lends two disjoint buffers and a fourth word with the new pointer.
        unsafe {
            let header = list as *mut usize;
            assert_eq!(header.read(), 1);
            assert_eq!(header.add(2).read(), 1);
            let new = header.add(3).read();
            std::ptr::copy_nonoverlapping(header.add(1).read() as *const u8, new as *mut u8, ITEM_LEN);
            header.add(1).write(new);
            header.write(2);
        }
    }
    let mut old = [stand_in::Item([0x33; ITEM_LEN]), stand_in::Item([0x44; ITEM_LEN])];
    let mut new = [stand_in::Item([0; ITEM_LEN]); 2];
    let ptr = new.as_mut_ptr() as usize;
    let mut header = [1usize, old.as_mut_ptr() as usize, 1, ptr];
    let bytes = std::array::from_fn(|i| 255 - i as u8);
    // SAFETY: a full one-item list, and grow supplies two aligned slots.
    unsafe {
        Push::GrowOne(grow)
            .append(header.as_mut_ptr() as usize, || Item(bytes))
            .unwrap();
    }
    assert_eq!(header[..3], [2, ptr, 2]);
    assert_eq!(new[0].0, old[0].0);
    assert_eq!(new[1].0, bytes);
    assert_eq!(old[1].0, [0x44; ITEM_LEN]);
}

#[test]
fn invalid_growth_stops_before_cloning_or_writing() {
    unsafe extern "C-unwind" fn broken(list: usize) {
        // SAFETY: the final two words supply the deliberately malformed result.
        unsafe {
            let h = list as *mut usize;
            h.write(h.add(3).read());
            h.add(1).write(h.add(4).read());
        }
    }
    let mut items = [stand_in::Item([0xaa; ITEM_LEN]); 2];
    let ptr = items.as_mut_ptr() as usize;
    for (cap, after) in [(1, ptr), (2, 0), (2, ptr + 1), (2, usize::MAX - 7)] {
        let mut header = [1usize, ptr, 1, cap, after];
        // SAFETY: the bad header must be rejected without following its pointer.
        let result = unsafe {
            Push::GrowOne(broken).append(header.as_mut_ptr() as usize, || panic!("built too early"))
        };
        assert_eq!(result, Err(SidebarError::InvalidGrowth));
        assert_eq!(header[2], 1);
        assert_eq!(items[1].0, [0xaa; ITEM_LEN]);
    }
}

#[test]
fn a_non_appending_full_push_cannot_report_success() {
    unsafe extern "C-unwind" fn no_op(_: usize, _: usize) {}
    let mut sidebar = sidebar();
    sidebar.functions.push = Push::Full(no_op);
    let mut list = list();
    stand_in::take();
    // SAFETY: stand-in header and functions. The push deliberately leaves len alone.
    let result = unsafe {
        sidebar.extend(&ProcessMemory, list.address(), &labels(), &PhoeCordPage::ALL, None)
    };
    assert_eq!(result, Err(SidebarError::PushFailed));
    assert_eq!(list.items().len(), 5);
    assert!(stand_in::take().rows.is_empty());
}

#[test]
fn old_cached_layout_deserializes_without_assuming_a_push_abi() {
    use phoecord_sigs::table::Layouts;
    let mut layouts = Layouts::missed("fixture");
    layouts.sidebar_push_grow_only = Ok(true);
    let mut json = serde_json::to_value(&layouts).unwrap();
    assert_eq!(serde_json::from_value::<Layouts>(json.clone()).unwrap(), layouts);
    json.as_object_mut().unwrap().remove("sidebar_push_grow_only");
    assert!(serde_json::from_value::<Layouts>(json).unwrap().sidebar_push_grow_only.is_err());
}

fn labels() -> Labels {
    Labels {
        heading: "PhoeCord",
        pages: [
            "PhoeCord",
            "Plugins",
            "Themes",
            "Backup",
            "Experiments",
            "Sessions",
            "Implicit Friends",
            "QuestMaster",
        ],
    }
}

#[test]
fn inline_context_copies_only_the_context_and_retains_exactly_its_arcs() {
    let counts = [const { AtomicUsize::new(7) }; 7];
    let mut source = [0usize; CAPTURES_MAX / 8];
    for (word, count) in source.iter_mut().zip(&counts) {
        *word = count as *const AtomicUsize as usize;
    }
    let mut copy = [usize::MAX; CAPTURES_MAX / 8];
    // SAFETY: separate buffers, with every source field pointing to a live counter.
    unsafe {
        clone_inline_context(
            copy.as_mut_ptr() as usize,
            source.as_ptr() as usize,
            CAPTURES_2498,
        );
    }
    assert_eq!(copy[..7], source[..7]);
    assert_eq!(copy[7..], [usize::MAX; 5]);
    assert_eq!(counts.map(AtomicUsize::into_inner), [7, 8, 7, 7, 8, 8, 7]);
}

#[test]
fn inline_sidebar_rejects_invalid_offsets_before_using_the_list() {
    let functions = Functions {
        clone_context: None,
        ..stand_in::FUNCTIONS
    };
    for counted in [&[][..], &[0], &[7], &[0x30], &[8, 8]] {
        let layout = CaptureLayout {
            counted,
            ..CAPTURES_2208
        };
        // SAFETY: stand-in functions and vtable, no rows are built.
        let result = unsafe { Sidebar::new(&ProcessMemory, functions, stand_in::vtable(), layout) };
        assert!(matches!(result, Err(SidebarError::InvalidLayout)));
    }
    assert!(
        !CaptureLayout {
            weak: CAPTURES_MAX + 8,
            ..CAPTURES_2498
        }
        .valid_inline()
    );
}

#[test]
fn inline_extend_retains_the_donor_once_per_new_page_and_clones_weak() {
    unsafe extern "C-unwind" fn unexpected(_: usize) {
        panic!("stand-in list has room");
    }
    let functions = Functions {
        push: Push::GrowOne(unexpected),
        clone_context: None,
        ..stand_in::FUNCTIONS
    };
    let counts = [AtomicUsize::new(1), AtomicUsize::new(2)];
    let mut list = List::new();
    list.push_row(1, 100, false);
    for (&at, count) in CAPTURES_2208.counted.iter().zip(&counts) {
        list.set_captured(0, at, count as *const AtomicUsize as u64);
    }
    stand_in::take();
    // SAFETY: the stand-in row contains real, live strong counts for the whole call.
    unsafe {
        let sidebar =
            Sidebar::new(&ProcessMemory, functions, stand_in::vtable(), CAPTURES_2208).unwrap();
        sidebar
            .extend(
                &ProcessMemory,
                list.address(),
                &labels(),
                &PhoeCordPage::ALL[..2],
                None,
            )
            .unwrap();
    }
    let built = stand_in::take();
    assert_eq!(list.items().len(), 5);
    assert_eq!(list.items()[1].kind(), DIVIDER);
    assert_eq!(list.items()[2].kind(), HEADING);
    assert_eq!(list.items()[2].text_at(8), labels().heading);
    assert_eq!((built.context_clones, built.weak_clones), (0, 2));
    assert_eq!(built.rows.len(), 2);
    for row in built.rows {
        assert_eq!(row.captures[CAPTURES_2208.page], CARRIER);
        assert_eq!(row.captures[0x30..0x50], stand_in::captures(1)[0x30..0x50]);
    }
    assert_eq!(counts.map(AtomicUsize::into_inner), [3, 4]);
}

fn sidebar() -> Sidebar {
    // SAFETY: the functions and the vtable are the stand-ins.
    unsafe {
        Sidebar::new(
            &ProcessMemory,
            stand_in::FUNCTIONS,
            stand_in::vtable(),
            CAPTURES_2208,
        )
    }
    .expect("the stand-in vtable has the right shape")
}

fn extend(list: &mut List, selected: Option<PhoeCordPage>) -> Result<(), SidebarError> {
    // SAFETY: the list is a stand-in one, extended once.
    unsafe {
        sidebar().extend(
            &ProcessMemory,
            list.address(),
            &labels(),
            &PhoeCordPage::ALL,
            selected,
        )
    }
}

/// Account (selected), appearance and developer, with their own icons, between a heading and a
/// divider.
fn list() -> List {
    let mut list = List::new();
    list.push_kind(2);
    list.push_row(1, 100, true);
    list.push_row(11, 111, false);
    list.push_kind(7);
    list.push_row(CARRIER, 116, false);
    list
}

#[test]
fn a_divider_a_heading_and_eight_rows_follow_the_clients_items() {
    let mut list = list();
    stand_in::take();
    assert_eq!(extend(&mut list, None), Ok(()));
    let kinds: Vec<u32> = list.items().iter().map(|i| i.kind()).collect();
    assert_eq!(kinds, [2, 0, 0, 7, 0, 7, 2, 0, 0, 0, 0, 0, 0, 0, 0]);
    assert_eq!(list.items()[6].text_at(8), "PhoeCord");

    let built = stand_in::take();
    let ids: Vec<&str> = built.rows.iter().map(|r| r.id.as_str()).collect();
    assert_eq!(
        ids,
        [
            "phoecord-sidebar-main",
            "phoecord-sidebar-plugins",
            "phoecord-sidebar-themes",
            "phoecord-sidebar-backup",
            "phoecord-sidebar-experiments",
            "phoecord-sidebar-sessions",
            "phoecord-sidebar-implicit",
            "phoecord-sidebar-quests"
        ]
    );
    let names: Vec<&str> = built.rows.iter().map(|r| r.label.as_str()).collect();
    assert_eq!(
        names,
        [
            "PhoeCord",
            "Plugins",
            "Themes",
            "Backup",
            "Experiments",
            "Sessions",
            "Implicit Friends",
            "QuestMaster"
        ]
    );
    // Developer's and appearance's icons are there to borrow; for the others the first row's.
    let icons: Vec<u16> = built.rows.iter().map(|r| r.icon).collect();
    assert_eq!(icons, [116, 100, 111, 100, 116, 100, 100, 111]);
    assert!(built.rows.iter().all(|r| !r.selected && r.flag == 0));
    // Each row's click is a counted copy of the first client row's, sent to the carrier page.
    assert_eq!((built.context_clones, built.weak_clones), (8, 8));
    for row in &built.rows {
        assert_eq!(row.captures[..0x50], stand_in::captures(1)[..0x50]);
        assert_eq!(row.captures[0x50], CARRIER);
    }
}

#[test]
fn every_page_row_gets_a_wrapper_with_the_clients_drop_size_and_align() {
    let mut list = list();
    assert_eq!(extend(&mut list, None), Ok(()));
    let client = stand_in::vtable();
    let tables: Vec<usize> = list
        .items()
        .iter()
        .filter(|i| i.kind() == 0)
        .map(|i| i.word(0x58) as usize)
        .collect();
    assert_eq!(tables.len(), 11);
    assert!(tables.iter().all(|t| *t != client));
    // The three client rows share one; PhoeCord's eight each have their own.
    assert!(tables[..3].iter().all(|t| *t == tables[0]));
    let mut own = tables[2..].to_vec();
    own.sort_unstable();
    own.dedup();
    assert_eq!(own.len(), 9);
    for table in tables {
        // SAFETY: a vtable of at least six words.
        let (theirs, ours) = unsafe {
            (
                *(client as *const [usize; 3]),
                *(table as *const [usize; 3]),
            )
        };
        assert_eq!(theirs, ours, "drop glue, size, alignment");
    }
}

#[test]
fn a_selected_page_is_highlighted_and_no_client_row_is() {
    let mut list = list();
    stand_in::take();
    assert_eq!(extend(&mut list, Some(PhoeCordPage::Themes)), Ok(()));
    let selected: Vec<bool> = stand_in::take().rows.iter().map(|r| r.selected).collect();
    assert_eq!(
        selected,
        [false, false, true, false, false, false, false, false]
    );
    let client: Vec<u8> = [1, 2, 4].map(|i| list.items()[i].byte(0xa2)).to_vec();
    assert_eq!(client, [0, 0, 0]);
}

#[test]
fn the_open_row_boxed_with_its_sub_pages_is_a_page_row_too() {
    // PhoeCord's page is open, so the client's open row is developer's.
    let mut list = List::new();
    list.push_row(1, 100, false);
    list.push_open_row(CARRIER, 116);
    stand_in::take();
    assert_eq!(extend(&mut list, Some(PhoeCordPage::Main)), Ok(()));
    let open = list.open_row(1);
    // Wrapped like the other client rows, so a click on it closes PhoeCord's page.
    assert_eq!(open.word(0x58), list.items()[0].word(0x58));
    assert_ne!(open.word(0x58) as usize, stand_in::vtable());
    assert_eq!(open.byte(0xa2), 0, "no client row is highlighted");
    assert_eq!(stand_in::take().rows[0].icon, 116, "developer's icon");
}

#[test]
fn the_open_rows_click_can_be_the_one_copied() {
    let mut list = List::new();
    list.push_open_row(1, 100);
    stand_in::take();
    assert_eq!(extend(&mut list, None), Ok(()));
    assert_eq!(stand_in::take().rows.len(), 8);
    assert_eq!(list.open_row(0).byte(0xa2), 1);
}

#[test]
fn an_item_of_kind_5_without_a_page_row_in_its_box_is_left_alone() {
    let mut list = list();
    list.push_open_row(8, 108);
    list.set_word(5, 0x50, 0x10);
    assert_eq!(extend(&mut list, Some(PhoeCordPage::Main)), Ok(()));
    assert_eq!(list.items()[5].kind(), 5);
    assert_eq!(list.items()[5].word(0x50), 0x10);
}

#[test]
fn with_nothing_selected_the_clients_highlight_stays() {
    let mut list = list();
    assert_eq!(extend(&mut list, None), Ok(()));
    assert_eq!(list.items()[1].byte(0xa2), 1);
}

/// The only test that clicks, and so the only one that touches [`SELECTION`].
#[test]
fn a_click_sets_the_selection_and_then_runs_the_clients_click() {
    static SEEN: Mutex<()> = Mutex::new(());
    let _one = SEEN.lock();
    let mut list = list();
    assert_eq!(extend(&mut list, None), Ok(()));
    let items = list.items();
    let (client_row, plugins_row) = (&items[4], &items[8]);
    for slot in 0..3 {
        stand_in::take();
        // SAFETY: each is a page row of the extended list.
        let returned = unsafe { stand_in::click(plugins_row, slot, 0x22, 0x33) };
        assert_eq!(SELECTION.current(), Some(PhoeCordPage::Plugins));
        let calls = stand_in::take().clicks;
        assert_eq!(calls.len(), 1);
        assert_eq!(
            (calls[0].slot, calls[0].data, calls[0].window, calls[0].app),
            (slot, plugins_row.word(0x50) as usize, 0x22, 0x33)
        );
        assert_eq!(
            calls[0].selected_then,
            Some(PhoeCordPage::Plugins),
            "set before the client navigates"
        );
        assert_eq!(returned, 0x5107 + slot);
        // SAFETY: as above.
        unsafe { stand_in::click(client_row, slot, 0, 0) };
        assert_eq!(SELECTION.current(), None);
        let calls = stand_in::take().clicks;
        assert_eq!(calls[0].data, client_row.word(0x50) as usize);
    }
    for (index, page) in PhoeCordPage::ALL.into_iter().enumerate() {
        // SAFETY: as above.
        unsafe { stand_in::click(&items[7 + index], 2, 0, 0) };
        assert_eq!(SELECTION.current(), Some(page));
    }
    SELECTION.select(None);
}

#[test]
fn without_a_client_page_row_to_copy_nothing_is_added() {
    let mut empty = List::new();
    empty.push_kind(2);
    empty.push_kind(7);
    stand_in::take();
    assert_eq!(extend(&mut empty, None), Err(SidebarError::NoPageRow));
    assert_eq!(empty.items().len(), 2);

    // A row of another kind of click (the client's "Log Out") is not a page row.
    let mut other = list();
    for i in [1, 2, 4] {
        other.set_word(i, 0x58, 0x1234);
    }
    assert_eq!(extend(&mut other, None), Err(SidebarError::NoPageRow));
    assert_eq!(other.items().len(), 5);
    let built = stand_in::take();
    assert!(built.rows.is_empty() && built.context_clones == 0 && built.weak_clones == 0);
}

#[test]
fn captures_that_do_not_look_like_a_page_rows_are_not_copied() {
    // The context's tag, a null count, and a page the client does not have.
    for (offset, value) in [(0x00, 7), (0x08, 0), (0x20, 0), (0x38, 0), (0x50, 30)] {
        let mut list = List::new();
        list.push_row(1, 100, true);
        list.set_captured(0, offset, value);
        stand_in::take();
        assert_eq!(
            extend(&mut list, Some(PhoeCordPage::Main)),
            Err(SidebarError::NoPageRow),
            "{offset:#x}"
        );
        assert_eq!(stand_in::take().context_clones, 0);
        assert_eq!(list.items()[0].byte(0xa2), 1, "left as it was");
        assert_eq!(list.items()[0].word(0x58) as usize, stand_in::vtable());
    }
}

#[test]
fn what_is_not_a_list_is_left_alone() {
    stand_in::take();
    // cap, ptr, len: a null pointer, more items than room, too many items, a crooked pointer.
    for header in [[8, 0, 1], [1, 8, 2], [100_000, 8, 100_000], [8, 9, 1]] {
        let header: [u64; 3] = header;
        // SAFETY: nothing is read through the pointer of such a header.
        let result = unsafe {
            sidebar().extend(
                &ProcessMemory,
                header.as_ptr() as usize,
                &labels(),
                &PhoeCordPage::ALL,
                None,
            )
        };
        assert_eq!(result, Err(SidebarError::NotAList), "{header:?}");
    }
    // SAFETY: an address nothing is at.
    let result =
        unsafe { sidebar().extend(&ProcessMemory, 0x10, &labels(), &PhoeCordPage::ALL, None) };
    assert_eq!(result, Err(SidebarError::Unreadable));
    assert!(stand_in::take().rows.is_empty());
}

#[test]
fn a_vtable_of_another_shape_is_refused() {
    for words in [
        [1, 0x20, 8, 1, 1, 1],
        [1, 0x58, 16, 1, 1, 1],
        [1, 0x58, 8, 1, 1, 0],
        [0, 0x58, 8, 1, 1, 1],
    ] {
        let words: [usize; 6] = words;
        // SAFETY: nothing of it is called.
        let made = unsafe {
            Sidebar::new(
                &ProcessMemory,
                stand_in::FUNCTIONS,
                words.as_ptr() as usize,
                CAPTURES_2208,
            )
        };
        assert_eq!(made.err(), Some(SidebarError::OtherVtable), "{words:?}");
    }
}

#[test]
fn the_selection_stands_only_for_its_view_on_the_carrier_page() {
    let selection = Selection::new();
    assert_eq!(selection.shown(0xA, CARRIER), None);
    selection.select(Some(PhoeCordPage::Backup));
    assert_eq!(selection.shown(0xA, CARRIER), Some(PhoeCordPage::Backup));
    assert_eq!(selection.shown(0xA, CARRIER), Some(PhoeCordPage::Backup));
    assert_eq!(selection.shown(0xA, 1), None, "the client went elsewhere");
    assert_eq!(selection.current(), None);
    assert_eq!(selection.shown(0xA, CARRIER), None, "and it stays dropped");

    selection.select(Some(PhoeCordPage::Main));
    assert_eq!(selection.shown(0xA, CARRIER), Some(PhoeCordPage::Main));
    assert_eq!(selection.shown(0xB, CARRIER), None, "settings opened again");

    // A new selection is not tied to the view of the one before.
    selection.select(Some(PhoeCordPage::Plugins));
    assert_eq!(selection.shown(0xB, CARRIER), Some(PhoeCordPage::Plugins));
}

#[test]
fn the_sidebars_strings_exist_in_both_languages() {
    for lang in ["en", "ru"] {
        let tr = phoecord_i18n::Localizer::new(lang);
        let keys = PhoeCordPage::ALL.map(PhoeCordPage::title_key);
        for key in keys.into_iter().chain(["phoenix-sidebar-heading"]) {
            assert!(tr.try_t(key).is_some(), "{lang} lacks {key}");
        }
    }
}

#[test]
fn labels_follow_the_pages_order() {
    let made = Labels::new(&|key| format!("<{key}>")).unwrap();
    assert_eq!(made.heading, "<phoenix-sidebar-heading>");
    for page in PhoeCordPage::ALL {
        assert_eq!(made.page(page), format!("<{}>", page.title_key()));
    }
}

#[test]
fn the_click_closure_is_told_by_each_checked_builds_layout() {
    // A closure of 0.1.0.2498: three counted pointers in the context, the weak handle at 0x38,
    // the page at 0x58.
    fn closure(layout: &CaptureLayout, page: u8) -> &'static [u64] {
        let mut words = vec![0u64; layout.len / 8];
        words[0] = 1;
        for offset in layout.counted {
            words[offset / 8] = 0x1000 + *offset as u64;
        }
        words[(layout.weak + 8) / 8] = 0x2000;
        words[layout.page / 8] = u64::from(page);
        Box::leak(words.into_boxed_slice())
    }
    for layout in [CAPTURES_2208, CAPTURES_2498] {
        let at = closure(&layout, 3).as_ptr() as usize;
        assert!(
            looks_like_captures(&ProcessMemory, at, &layout),
            "{layout:?}"
        );
        let at = closure(&layout, CLIENT_PAGES).as_ptr() as usize;
        assert!(
            !looks_like_captures(&ProcessMemory, at, &layout),
            "a page the client lacks"
        );
    }
    // A closure of the other build is not taken for this one's.
    let theirs = closure(&CAPTURES_2498, 3).as_ptr() as usize;
    assert!(!looks_like_captures(&ProcessMemory, theirs, &CAPTURES_2208));
    const { assert!(CAPTURES_2208.len <= CAPTURES_MAX && CAPTURES_2498.len <= CAPTURES_MAX) };
    assert_eq!(captures_for_build(Some("0.1.0.2208")), Some(CAPTURES_2208));
    assert_eq!(captures_for_build(Some("0.1.0.2498")), Some(CAPTURES_2498));
    assert_eq!(captures_for_build(Some("0.1.0.7")), None);
    assert_eq!(captures_for_build(None), None);
}

#[test]
fn a_row_vtable_of_the_other_builds_closure_size_is_refused() {
    let words: [usize; 6] = [0x1000, CAPTURES_2498.len, 8, 0x2000, 0x3000, 0x4000];
    // SAFETY: the vtable is the words above; the functions are the stand-ins'.
    let refused = unsafe {
        Sidebar::new(
            &ProcessMemory,
            stand_in::FUNCTIONS,
            words.as_ptr() as usize,
            CAPTURES_2208,
        )
    };
    assert!(matches!(refused, Err(SidebarError::OtherVtable)));
}

/// The loader calls `clone_context` as a function, so its match must start at the function's
/// entry. On 0.1.0.2498 the function opens with `push rsi` (`56`) before the code 0.1.0.2208's
/// match starts at; a match without it makes the call land after the push, and the closing
/// `pop rsi; ret` returns into garbage (a jump to address 1, live 2026-12-07).
#[test]
fn clone_context_matches_at_its_entry_on_both_builds() {
    let table: toml::Table = toml::from_str(crate::signatures::BUILTIN).expect("the table parses");
    let aob = |build: &str| {
        table["build"][build]["settings_sidebar_clone_context"]["aob"]
            .as_str()
            .expect("an aob")
            .to_owned()
    };
    assert!(aob("0.1.0.2208").starts_with("83 3A 01"));
    assert!(aob("0.1.0.2498").starts_with("56 83 3A 01"));
}
