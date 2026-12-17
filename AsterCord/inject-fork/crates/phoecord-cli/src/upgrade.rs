//! AsterCord only. Verification and prompting are separate from approved installation.
use crate::tf;
use anyhow::Result;
use phoecord_i18n::Localizer;
use phoecord_installer::system::{Env, RealSystem};
use phoecord_installer::update::{self, Checked, HttpFetch, Kind, Updater};
use phoecord_installer::update_splash;
use phoecord_proxy::config::{Config, Paths};


use phoecord_loader::ipc::Health;

fn updater<'a>(paths: &Paths, fetch: &'a dyn update::Fetch) -> Updater<'a> {
    let exe = std::env::current_exe().unwrap_or_default();
    Updater::system(&paths.data, &exe, fetch)
}

fn auto_enabled(paths: &Paths) -> bool {
    Config::load(&paths.config).map_or(true, |c| update::auto_enabled(&c.extra))
}

fn claim(s:&mut update::State,h:Health,now:u64)->bool {
    let build=h.discord_build;
    if !h.degraded || build.is_empty() || build.len()>40 ||
        !(build=="unknown" || build.bytes().all(|b|b.is_ascii_digit()||b==b'.')) {return false;}
    s.degraded_checks.retain(|_,t|now.saturating_sub(*t)<300 && *t<=now);
    if s.degraded_checks.contains_key(&build) || s.degraded_checks.len()>=8 {return false;}
    s.degraded_checks.insert(build.clone(),now);
    s.degraded_build=Some(build);
    s.degraded_reasons=h.degraded_reasons.into_iter().take(3).map(|r|r.chars().take(64).collect()).collect();
    true
}

fn check(paths:&Paths, manual:bool, health:Option<Health>)->Result<()> {
    let u=updater(paths,&HttpFetch);
    if u.kind!=Kind::AsterCordInject || u.url.is_empty() || u.portable {
        if manual {println!("AsterCord: update repository or managed install unavailable.");}
        return Ok(());
    }
    if !manual && (!u.configured() || !auto_enabled(paths)) {return Ok(());}
    std::fs::create_dir_all(&u.dir)?;
    // A startup and its health report can arrive together. Queue the report behind the check.
    let _lock=std::fs::OpenOptions::new().create(true).truncate(false).read(true).write(true).open(u.dir.join("update.lock"))?;
    _lock.lock()?;
    // Another updater may have replaced the binary while this process waited on the lock.
    if u.state().applied.is_some_and(|a| a.to!=u.current.to_string() && a.from==u.current.to_string()) {
        return Ok(());
    }
    let now=update::now();
    let forced=manual || health.is_some();
    if let Some(h)=health {
        let mut s=u.state();
        if !claim(&mut s,h,now) {return Ok(());}
        u.save(&s)?;
    }
    let result=u.check(now,forced)?;
    let Checked::Ready(p)=result else {
        if manual {println!("AsterCord {}: {result:?}",u.current);}
        return Ok(());
    };
    let mut s=u.state();
    if !manual && s.prompted_version.as_ref()==Some(&p.version) {return Ok(());}
    let zip=u.dir.join(&p.file);
    update::verify_update(&zip,&u.dir.join(update::SUMS),&u.dir.join(update::SUMS_SIG),&p.version)?;
    let helper=std::env::current_exe()?.with_file_name("aster-updater.exe");
    if !helper.is_file() {
        anyhow::bail!("AsterCord {} verified. Missing aster-updater.exe. Repair the installation.",p.version);
    }
    s.prompted_version=Some(p.version.clone());
    u.save(&s)?;
    if let Err(e)=std::process::Command::new(helper).arg("--update-prompt").arg(u.dir.join("state.json")).spawn(){
        s.prompted_version=None;
        u.save(&s)?;
        return Err(e.into());
    }
    if manual {println!("AsterCord {} verified. Confirm in the update window.",p.version);}
    Ok(())
}

fn background(paths:&Paths,health:Option<Health>) {
    if let Err(e)=check(paths,false,health) {tracing::warn!("AsterCord update: {e:#}");}
}

fn copy_paths(p:&Paths)->Paths {Paths{config:p.config.clone(),data:p.data.clone()}}

pub fn enabled(paths:&Paths)->bool {
    updater(paths,&HttpFetch).configured() && auto_enabled(paths)
}

pub fn watch_updates(paths:&Paths) {
    if !updater(paths,&HttpFetch).configured() {return;}
    let p=copy_paths(paths);
    let (tx,rx)=std::sync::mpsc::sync_channel(4);
    phoecord_proxy::ipc::on_degraded(Box::new(move |h|{let _=tx.try_send(h);}));
    std::thread::spawn(move ||{
        background(&p,None);
        loop {
            match rx.recv_timeout(std::time::Duration::from_secs(update::RECHECK_EVERY)){
                Ok(h)=>background(&p,Some(h)),
                Err(std::sync::mpsc::RecvTimeoutError::Timeout)=>background(&p,None),
                Err(_)=>break,
            }
        }
    });
}

#[test]
fn cooldown_is_per_discord_build(){
    let mut s=update::State::default();
    let bad=|v:&str|Health::report(v.into(),false,true,true);
    assert!(!claim(&mut s,Health::report("1".into(),true,true,true),1));
    assert!(claim(&mut s,bad("1"),2));
    assert!(claim(&mut s,bad("2"),3));
    assert!(!claim(&mut s,bad("1"),301));
    assert!(claim(&mut s,bad("1"),302));
}

pub fn splash_done(paths: &Paths) {
    update_splash::finish(&paths.data, update::now(), &update_splash::Outcome::Started);
}

/// Check only after launch. A successful check may show a native prompt.
pub fn spawn_launch_check(paths:&Paths)->std::thread::JoinHandle<()> {
    let p=copy_paths(paths);
    std::thread::spawn(move||background(&p,None))
}

pub fn resume_launch(_paths: &Paths, l10n: &Localizer) -> Result<()> {
    println!("{}", l10n.t("cli-resume-launch-none"));
    Ok(())
}

/// `phoecord upgrade`: check now (ignoring the daily limit) and download a newer release.
pub fn run(paths:&Paths,_l10n:&Localizer)->Result<()> {
    check(paths,true,None)
}

fn stop_all() -> Result<Vec<u32>> {
    let env = Env::system()?;
    phoecord_installer::uninstall::stop_proxies(&env, &RealSystem)
}

/// `phoecord stop`: stop the running proxies of this install (the Windows setup runs it before it
/// replaces files).
pub fn stop(l10n: &Localizer) -> Result<()> {
    let pids = stop_all()?;
    if pids.is_empty() {
        println!("{}", l10n.t("cli-stop-none"));
    }
    for pid in pids {
        println!(
            "{}",
            tf(l10n, "cli-uninstall-stopped", &[("pid", &pid.to_string())])
        );
    }
    Ok(())
}
