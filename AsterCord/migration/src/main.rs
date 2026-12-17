//! A read-only migration filter. The caller owns backup, installation and rollback.

mod rules;

use std::{
    env, fs::File,
    io::{self, IsTerminal, Read, Write},
    path::Path,
    process::ExitCode,
};
use toml_edit::{DocumentMut, InlineTable, Item, Table, TableLike, value};

type Result<T> = std::result::Result<T, &'static str>;
const LIMIT: u64 = 8 * 1024 * 1024;
const INVALID: &str = "Invalid destination configuration";

fn read(path: &Path) -> Result<String> {
    let file = File::open(path).map_err(|_| "Cannot open input")?;
    let info = file.metadata().map_err(|_| "Cannot inspect input")?;
    if !info.is_file() || info.len() > LIMIT {
        return Err("Expected a regular input file up to 8 MiB");
    }
    let mut text = String::new();
    file.take(LIMIT + 1)
        .read_to_string(&mut text)
        .map_err(|_| "Cannot read UTF-8 input")?;
    if text.len() as u64 > LIMIT {
        return Err("Input exceeds 8 MiB");
    }
    Ok(text)
}

fn table<'a>(parent: &'a mut dyn TableLike, key: &str) -> Result<&'a mut dyn TableLike> {
    if !parent.contains_key(key) {
        let mut section = Table::new();
        section.set_implicit(key == "plugins");
        parent.insert(key, Item::Table(section));
    }
    parent.get_mut(key).and_then(Item::as_table_like_mut).ok_or(INVALID)
}

fn migrate(json: &str, original: &str, apply: bool) -> Result<String> {
    let source: serde_json::Value = serde_json::from_str(json.trim_start_matches('\u{feff}'))
        .map_err(|_| "Invalid source JSON")?;
    let source = source.get("plugins").and_then(|v| v.as_object())
        .ok_or("Missing source plugins object")?;
    let text = original.strip_prefix('\u{feff}').unwrap_or(original);
    let mut doc = text.parse::<DocumentMut>().map_err(|_| INVALID)?;
    let inline = doc.get("plugins").is_some_and(Item::is_inline_table);
    let plugins = table(doc.as_table_mut(), "plugins")?;
    if plugins.iter().any(|(_, p)| !p.is_table_like()) {
        return Err(INVALID);
    }

    let mut candidates = String::new();
    for &(id, host, settings) in rules::ALLOW {
        let Some(old) = source.get(id).filter(|v| v.get("enabled").and_then(|v| v.as_bool()) == Some(true)) else {
            continue;
        };
        if inline && !plugins.contains_key(host) {
            plugins.insert(host, value(InlineTable::new()));
        }
        let target = table(plugins, host)?;
        let mut changed = false;
        if let Some(enabled) = target.get("enabled") {
            if enabled.as_bool().ok_or(INVALID)? == false {
                continue;
            }
        } else {
            target.insert("enabled", value(true));
            changed = true;
        }
        for &(key, rule) in settings {
            if !target.contains_key(key) {
                if let Some(item) = old.get(key).and_then(|v| rule.parse(v)) {
                    target.insert(key, item);
                    changed = true;
                }
            }
        }
        if changed {
            candidates.push_str(id);
            candidates.push('\n');
        }
    }
    if candidates.is_empty() {
        return Ok(if apply { original.to_owned() } else { String::new() });
    }
    let mut output = doc.to_string();
    if text.contains("\r\n") && text.split_inclusive('\n').all(|s| !s.ends_with('\n') || s.ends_with("\r\n")) {
        output = output.replace("\r\n", "\n").replace('\n', "\r\n");
    }
    if original.starts_with('\u{feff}') {
        output.insert(0, '\u{feff}');
    }
    if output.len() as u64 > LIMIT || output.parse::<DocumentMut>().is_err() {
        return Err("Cannot safely serialize destination");
    }
    Ok(if apply { output } else { candidates })
}

fn run() -> Result<()> {
    let args: Vec<_> = env::args_os().skip(1).collect();
    let apply = match args.as_slice() {
        [_, _] => false,
        [_, _, mode] if mode == "--apply" => true,
        _ => return Err("Usage: aster-migrate SETTINGS_JSON CONFIG_TOML [--apply]"),
    };
    let mut out = io::stdout().lock();
    if apply && out.is_terminal() {
        return Err("Redirect --apply output to a separate, private file");
    }
    let json = read(Path::new(&args[0]))?;
    let config = read(Path::new(&args[1]))?;
    let result = migrate(&json, &config, apply)?;
    out.write_all(result.as_bytes()).and_then(|_| out.flush()).map_err(|_| "Cannot write output")
}

fn main() -> ExitCode {
    match run() {
        Ok(()) => ExitCode::SUCCESS,
        Err(message) => {
            eprintln!("{message}");
            ExitCode::FAILURE
        }
    }
}

#[cfg(test)]
mod tests;
