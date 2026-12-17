// Discord Snowflake timestamps start at 2015-01-01 UTC. No WASI clock or locale needed.
pub fn stamp(id: u64, utc: bool) -> Option<String> {
    if id < 1 << 22 { return None; }
    let ms = (id >> 22) + if utc { 0 } else { 9 * 3_600_000 };
    let mut days = ms / 86_400_000;
    let leap = |year| year % 4 == 0 && (year % 100 != 0 || year % 400 == 0);
    let mut year = 2015;
    loop {
        let span = if leap(year) { 366 } else { 365 };
        if days < span { break; }
        days -= span;
        year += 1;
    }
    let mut month = 1;
    for span in [31, if leap(year) { 29 } else { 28 },31,30,31,30,31,31,30,31,30,31] {
        if days < span { break; }
        days -= span;
        month += 1;
    }
    let zone = if utc { "UTC" } else { "JST" };
    Some(format!("{year}/{month:02}/{:02}  {:02}:{:02}:{:02} {zone}",
        days + 1, ms/3_600_000 % 24, ms/60_000 % 60, ms/1_000 % 60))
}

#[cfg(test)]
mod tests {
    use super::stamp;
    #[test]
    fn invalid_and_boundaries() {
        assert!(stamp(0, false).is_none());
        assert_eq!(stamp(1 << 22, false).unwrap(), "2015/01/01  09:00:00 JST");
        assert_eq!(stamp((365 * 86_400_000u64 - 1) << 22, false).unwrap(), "2016/01/01  08:59:59 JST");
        assert_eq!(stamp((424 * 86_400_000u64) << 22, true).unwrap(), "2016/02/29  00:00:00 UTC");
        assert_eq!(stamp(175928847299117063, true).unwrap(), "2016/04/30  11:18:25 UTC");
        assert!(stamp(u64::MAX, false).unwrap().starts_with("2154/"));
    }
}
