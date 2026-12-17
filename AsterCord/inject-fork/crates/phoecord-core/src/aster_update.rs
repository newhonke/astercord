//! Build-time identity shared by the loader and updater.
pub fn version() -> &'static str {
    option_env!("ASTERCORD_VERSION").unwrap_or("0.5.0")
}
pub fn repository() -> Option<&'static str> {
    let repo = option_env!("ASTERCORD_REPO")?;
    let (owner,name) = repo.split_once('/')?;
    let valid = |s: &str| !s.is_empty() && !s.starts_with('.') && s.bytes().all(|b| b.is_ascii_alphanumeric() || b"-_.".contains(&b));
    (valid(owner) && valid(name) && !(owner.eq_ignore_ascii_case("nanda070") && name.eq_ignore_ascii_case("phoecord"))).then_some(repo)
}

// All writers serialize state changes. The loader skips busy files and retries later.
pub fn lock(dir: &std::path::Path) -> std::io::Result<std::fs::File> {
    let f=std::fs::OpenOptions::new().create(true).truncate(false).read(true).write(true).open(dir.join("update.lock"))?;
    f.try_lock()?;
    Ok(f)
}
