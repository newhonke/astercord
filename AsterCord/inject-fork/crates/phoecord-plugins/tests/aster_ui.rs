use std::collections::BTreeSet;
use phoecord_core::Layer;
use phoecord_i18n::Localizer;
use phoecord_plugins::aster_tools::index;
#[derive(Clone,Default)]
struct Row {
    id:String, name:String, description:String, byline:String, enabled:bool,
    controls:Vec<()>, layers:Vec<Layer>, crashed:Option<String>, rights:Vec<String>
}
struct Source<'a>{ui:&'a dyn Fn(&str)->String,packages:&'a [String],rows:Vec<Row>}
mod settings{
    use super::*;
    pub struct Section{pub rows:Vec<Row>}
    pub struct Data{pub sections:Vec<Section>}
    pub fn page(src:&Source<'_>,_:&str)->Data{Data{sections:vec![Section{rows:src.rows.clone()}]}}
}
/// Vencord's filter of the plugin list.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Hash)]
pub enum Filter {
    #[default]
    All,
    Favorites,
    On,
    Off,
    /// Added since the page was last visited ([`super::plugin_marks`]).
    New,
    /// Installed packages.
    User,
    /// Plugins other plugins build on, which Vencord names `…API`.
    Api,
}

impl Filter {
    pub const ALL: [Filter; 7] = [
        Filter::All,
        Filter::Favorites,
        Filter::On,
        Filter::Off,
        Filter::New,
        Filter::User,
        Filter::Api,
    ];

    fn key(self) -> &'static str {
        match self {
            Filter::All => "phoenix-plugins-filter-all",
            Filter::Favorites => "phoenix-plugins-filter-favorites",
            Filter::On => "phoenix-plugins-filter-on",
            Filter::Off => "phoenix-plugins-filter-off",
            Filter::New => "phoenix-plugins-filter-new",
            Filter::User => "phoenix-plugins-filter-user",
            Filter::Api => "phoenix-plugins-filter-api",
        }
    }

    /// Whether the list shows the plugin of `row`, a `package` or built in.
    fn keeps(self, row: &Row, package: bool, view: &View) -> bool {
        match self {
            Filter::All => true,
            Filter::Favorites => view.favorites.contains(&row.id),
            Filter::On => row.enabled,
            Filter::Off => !row.enabled,
            Filter::New => view.new.contains(&row.id),
            Filter::User => package,
            Filter::Api => row.name.ends_with("API"),
        }
    }
}

/// What the user has typed and picked at the top of the page, and what the page knows of the
/// plugins from [`super::plugin_marks`].
#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub struct View {
    pub query: String,
    pub filter: Filter,
    pub favorites: BTreeSet<String>,
    pub new: BTreeSet<String>,
    /// The picked tags: a plugin is shown when it has every one of them.
    pub tags: Vec<Layer>,
}

/// The tags a plugin can be filtered by, with their names.
pub const TAGS: [(Layer, &str); 3] = [
    (Layer::Network, "phoenix-plugins-tag-network"),
    (Layer::Ui, "phoenix-plugins-tag-ui"),
    (Layer::Theme, "phoenix-plugins-tag-theme"),
];

/// One plugin's card.
#[derive(Clone, Debug, PartialEq)]
pub struct Card {
    pub id: String,
    pub name: String,
    pub description: String,
    pub byline: String,
    pub enabled: bool,
    pub crashed: Option<String>,
    /// An installed WASM package: it can be removed.
    pub package: bool,
    /// What a package may do, in words; empty for a built-in plugin.
    pub rights: Vec<String>,
    /// Whether the card has a cog.
    pub has_settings: bool,
    pub favorite: bool,
}

#[derive(Clone, Debug, PartialEq)]
pub struct Page {
    pub title: String,
    pub subtitle: String,
    pub search_hint: String,
    pub filters: Vec<(Filter, String)>,
    pub view: View,
    pub install_label: String,
    pub settings_label: String,
    pub remove_label: String,
    /// Installed packages first, then the built-in plugins, each by name.
    pub cards: Vec<Card>,
    /// Shown instead of the cards when search and filter leave none.
    pub empty: Option<String>,
}

/// Whether `name` or `description` contains `query`, ignoring case; a blank query matches all.
fn matches(row: &Row, query: &str) -> bool {
    let q = query.trim().to_lowercase();
    let indexed = phoecord_plugins::aster_tools::index::matches(&row.id, &q);
    if matches!(q.as_str(), "旧設定" | "old" | "vencord" | "一部対応" | "組み込み") {
        return indexed;
    }
    q.is_empty()
        || indexed
        || [&row.name, &row.description]
            .iter()
            .any(|s| s.to_lowercase().contains(&q))
}

/// Every row of `src`, packages first, with whether it is a package.
fn rows(src: &Source<'_>) -> impl Iterator<Item = (Row, bool)> {
    let packages = src.packages;
    settings::page(src, "")
        .sections
        .into_iter()
        .flat_map(|s| s.rows)
        .map(move |mut r| {
            let package = packages.contains(&r.id);
            if !package {
                let key = format!("plugin-desc-{}",r.id);
                let localized = (src.ui)(&key);
                if !localized.is_empty() && localized != key && localized != format!("<{key}>") {
                    r.description = localized;
                }
                r.description = phoecord_plugins::aster_tools::index::describe(&r.id, &r.description);
            }
            (r, package)
        })
}

/// The page for `src` as `view` filters it.
pub fn page(src: &Source<'_>, view: &View) -> Page {
    let ui = src.ui;
    let cards: Vec<Card> = rows(src)
        .filter(|(r, package)| {
            matches(r, &view.query)
                && view.filter.keeps(r, *package, view)
                && view.tags.iter().all(|t| r.layers.contains(t))
        })
        .map(|(r, package)| Card {
            favorite: view.favorites.contains(&r.id),
            has_settings: !r.controls.is_empty(),
            package,
            id: r.id,
            name: r.name,
            description: r.description,
            byline: r.byline,
            enabled: r.enabled,
            crashed: r.crashed,
            rights: r.rights,
        })
        .collect();
    Page {
        title: format!("AsterCord  /  {}", ui("phoenix-plugins-title")),
        subtitle: format!("検索  ·  旧設定 / 一部対応 / Vencord　{}", ui("phoenix-plugins-sub")),
        search_hint: format!("{}  ·  旧設定 / 一部対応 / Vencord", ui("phoenix-plugins-search")),
        filters: Filter::ALL.map(|f| (f, ui(f.key()))).to_vec(),
        view: view.clone(),
        install_label: ui("phoenix-settings-install"),
        settings_label: ui("phoenix-plugins-settings"),
        remove_label: ui("phoenix-plugins-remove"),
        empty: cards.is_empty().then(|| ui("phoenix-settings-no-match")),
        cards,
    }
}


#[test]
fn plugins_and_filters() {
    let en=Localizer::new("en");
    let ja=Localizer::new("ja-JP");
    assert_eq!(ja.language(),"ja");
    let mut data:Vec<_>=phoecord_plugins::builtin().into_iter().map(|p|{
        let m=p.manifest();
        let key=format!("plugin-desc-{}",m.id);
        assert!(en.try_t(&key).is_some(),"{key}");
        assert_ne!(ja.t(&key),en.t(&key),"{key}");
        Row{id:m.id.clone(), name:m.name.clone(),description:m.description.clone(),..Default::default()}
    }).collect();
    data.push(Row{id:"dummy".into(),name:"Package".into(),description:"旧設定 一部対応".into(),..Default::default()});
    let src=Source{ui:&|key|ja.t(key),packages:&["dummy".into()],rows:data};
    let find=|q:&str|page(&src,&View{query:q.into(),..Default::default()});
    let old=find(" 旧設定 ");
    assert_eq!(old.cards.len(),index::ROWS.iter().filter(|r|r.3&&!r.1.is_empty()).count());
    assert!(old.cards.iter().all(|r|!r.package && r.description.starts_with("旧設定")));
    assert_eq!(find("一部対応").cards.len(),73);
    assert_eq!(find("serverinfo").cards[0].id,"aster_tools");
    assert!(find("calltimer").cards[0].description.contains("通話の経過時間"));
    assert!(find("旧設定 一部対応").cards[0].package);
    assert_eq!(find("Vencord").cards.len(),index::ROWS.iter().filter(|r|!r.1.is_empty()).count());
    assert!(find("unlisted-xyz").empty.is_some());
    assert!(old.title.contains("AsterCord")&&old.subtitle.contains("旧設定"));
}
