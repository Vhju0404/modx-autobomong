use crate::text::fold_vi;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum QuestKind {
    None,
    Mob,
    Gold,
    Kill,
    Thief,
}

impl QuestKind {
    pub fn key(&self) -> &'static str {
        match self {
            QuestKind::None => "",
            QuestKind::Mob => "mob",
            QuestKind::Gold => "gold",
            QuestKind::Kill => "kill",
            QuestKind::Thief => "thief",
        }
    }

    pub fn label(&self) -> &'static str {
        match self {
            QuestKind::None => "",
            QuestKind::Mob => "Pem quái",
            QuestKind::Gold => "Nhặt vàng",
            QuestKind::Kill => "Hạ người",
            QuestKind::Thief => "Săn ăn trộm",
        }
    }
}

pub struct MobDbEntry {
    pub name: &'static str,
    pub map_id: u16,
    pub template_id: i16,
}

pub const GOLD_ITEM_IDS: &[i16] = &[76, 188, 189, 190];

pub const MOB_DB: &[MobDbEntry] = &[
    MobDbEntry { name: "Mộc nhân", map_id: 14, template_id: 0 },
    MobDbEntry { name: "Khủng long", map_id: 1, template_id: 1 },
    MobDbEntry { name: "Lợn lòi", map_id: 8, template_id: 2 },
    MobDbEntry { name: "Quỷ đất", map_id: 15, template_id: 3 },
    MobDbEntry { name: "Khủng long mẹ", map_id: 2, template_id: 4 },
    MobDbEntry { name: "Lợn lòi mẹ", map_id: 9, template_id: 5 },
    MobDbEntry { name: "Quỷ đất mẹ", map_id: 16, template_id: 6 },
    MobDbEntry { name: "Thằn lằn bay", map_id: 3, template_id: 7 },
    MobDbEntry { name: "Phi long", map_id: 11, template_id: 8 },
    MobDbEntry { name: "Quỷ bay", map_id: 17, template_id: 9 },
    MobDbEntry { name: "Thằn lằn mẹ", map_id: 4, template_id: 10 },
    MobDbEntry { name: "Phi long mẹ", map_id: 12, template_id: 11 },
    MobDbEntry { name: "Quỷ bay mẹ", map_id: 18, template_id: 12 },
    MobDbEntry { name: "Ốc mượn hồn", map_id: 5, template_id: 13 },
    MobDbEntry { name: "Ốc sên", map_id: 13, template_id: 14 },
    MobDbEntry { name: "Heo Xayda mẹ", map_id: 20, template_id: 15 },
    MobDbEntry { name: "Heo rừng", map_id: 27, template_id: 16 },
    MobDbEntry { name: "Heo da xanh", map_id: 31, template_id: 17 },
    MobDbEntry { name: "Heo Xayda", map_id: 35, template_id: 18 },
    MobDbEntry { name: "Heo rừng mẹ", map_id: 28, template_id: 19 },
    MobDbEntry { name: "Heo xanh mẹ", map_id: 32, template_id: 20 },
    MobDbEntry { name: "Alien", map_id: 36, template_id: 21 },
    MobDbEntry { name: "Bulon", map_id: 30, template_id: 22 },
    MobDbEntry { name: "Ukulele", map_id: 34, template_id: 23 },
    MobDbEntry { name: "Quỷ mập", map_id: 38, template_id: 24 },
    MobDbEntry { name: "Tambourine", map_id: 29, template_id: 25 },
    MobDbEntry { name: "Drum", map_id: 33, template_id: 26 },
    MobDbEntry { name: "Akkuman", map_id: 37, template_id: 27 },
    MobDbEntry { name: "Không tặc", map_id: 29, template_id: 31 },
    MobDbEntry { name: "Quỷ đầu to", map_id: 33, template_id: 32 },
    MobDbEntry { name: "Quỷ địa ngục", map_id: 37, template_id: 33 },
    MobDbEntry { name: "Nappa", map_id: 68, template_id: 39 },
    MobDbEntry { name: "Soldier", map_id: 70, template_id: 40 },
    MobDbEntry { name: "Appule", map_id: 71, template_id: 41 },
    MobDbEntry { name: "Raspberry", map_id: 71, template_id: 42 },
    MobDbEntry { name: "Thằn lằn xanh", map_id: 72, template_id: 43 },
    MobDbEntry { name: "Quỷ đầu nhọn", map_id: 64, template_id: 44 },
    MobDbEntry { name: "Quỷ đầu vàng", map_id: 63, template_id: 45 },
    MobDbEntry { name: "Quỷ da tím", map_id: 66, template_id: 46 },
    MobDbEntry { name: "Quỷ già", map_id: 67, template_id: 47 },
    MobDbEntry { name: "Cá sấu", map_id: 73, template_id: 48 },
    MobDbEntry { name: "Dơi da xanh", map_id: 67, template_id: 49 },
    MobDbEntry { name: "Quỷ chim", map_id: 81, template_id: 50 },
    MobDbEntry { name: "Lính đầu trọc", map_id: 74, template_id: 51 },
    MobDbEntry { name: "Lính tai dài", map_id: 76, template_id: 52 },
    MobDbEntry { name: "Lính vũ trụ", map_id: 77, template_id: 53 },
    MobDbEntry { name: "Khỉ lông đen", map_id: 82, template_id: 54 },
    MobDbEntry { name: "Khỉ giáp sắt", map_id: 83, template_id: 55 },
    MobDbEntry { name: "Khỉ lông đỏ", map_id: 79, template_id: 56 },
    MobDbEntry { name: "Khỉ lông vàng", map_id: 80, template_id: 57 },
    MobDbEntry { name: "Xên con cấp 1", map_id: 92, template_id: 58 },
    MobDbEntry { name: "Xên con cấp 2", map_id: 93, template_id: 59 },
    MobDbEntry { name: "Xên con cấp 3", map_id: 94, template_id: 60 },
    MobDbEntry { name: "Xên con cấp 4", map_id: 96, template_id: 61 },
    MobDbEntry { name: "Xên con cấp 5", map_id: 97, template_id: 62 },
    MobDbEntry { name: "Xên con cấp 6", map_id: 98, template_id: 63 },
    MobDbEntry { name: "Xên con cấp 7", map_id: 99, template_id: 64 },
    MobDbEntry { name: "Xên con cấp 8", map_id: 100, template_id: 65 },
    MobDbEntry { name: "Tai tím", map_id: 106, template_id: 66 },
    MobDbEntry { name: "Abo", map_id: 107, template_id: 67 },
    MobDbEntry { name: "Kado", map_id: 109, template_id: 68 },
    MobDbEntry { name: "Da xanh", map_id: 110, template_id: 69 },
    MobDbEntry { name: "Khỉ lông xanh", map_id: 155, template_id: 78 },
    MobDbEntry { name: "Taburine Đỏ", map_id: 155, template_id: 79 },
    MobDbEntry { name: "Ếch mặt đỏ", map_id: 166, template_id: 86 },
    MobDbEntry { name: "Jinai", map_id: 166, template_id: 87 },
    MobDbEntry { name: "Máy đo sức mạnh", map_id: 42, template_id: 94 },
];

pub fn classify_quest(folded: &str) -> QuestKind {
    let s = match folded.find("phanthuong") {
        Some(idx) if idx > 0 => &folded[..idx],
        _ => folded,
    };
    if s.contains("antrom") || s.contains("tentrom") {
        return QuestKind::Thief;
    }
    if s.contains("diadiem") {
        return QuestKind::Mob;
    }
    if (s.contains("nhat") && s.contains("vang")) || s.contains("nhatvang") {
        return QuestKind::Gold;
    }
    if s.contains("danhbai") || s.contains("nguoi") {
        return QuestKind::Kill;
    }
    if s.contains("vang") {
        return QuestKind::Gold;
    }
    if s.contains("nhiemvuhangngay") && s.contains("tai") && (s.contains("ha") || s.contains("tieudiet")) {
        return QuestKind::Mob;
    }
    QuestKind::None
}

pub fn parse_mob_from_text(raw: &str, tile_map_names: &[String]) -> Option<(u16, i16, String)> {
    parse_mob_from_text_with_meta(raw, tile_map_names, &std::collections::HashMap::new())
}

pub fn parse_mob_from_text_with_meta(
    raw: &str,
    tile_map_names: &[String],
    mob_meta: &std::collections::HashMap<i16, crate::world::shared::MobTemplateMeta>,
) -> Option<(u16, i16, String)> {
    let low = raw.to_lowercase();
    let mut f = fold_vi(raw);
    if let Some(cut) = f.find("phanthuong") {
        f.truncate(cut);
    }
    let (mob_part, map_part) = if let Some(idx) = f.find("diadiem") {
        (f[..idx].to_string(), f[idx + 7..].to_string())
    } else if let Some(tai_pos) = low.find(" tại ").or_else(|| low.find(" tai ")) {
        let m_raw = &raw[..tai_pos];
        let after = &raw[tai_pos..];
        let after_skip = after
            .strip_prefix(" tại ")
            .or_else(|| after.strip_prefix(" tai "))
            .unwrap_or(after);
        let mut mp = fold_vi(after_skip);
        if let Some(c) = mp.find("phanthuong") {
            mp.truncate(c);
        }
        (fold_vi(m_raw), mp)
    } else {
        (f.clone(), String::new())
    };

    let mut best_len = 0usize;
    let mut best_tpl: Option<(i16, String, Option<u16>)> = None;
    for (&tid, m) in mob_meta {
        let nf = fold_vi(&m.name);
        if nf.len() >= 2 && mob_part.contains(&nf) && nf.len() > best_len {
            best_len = nf.len();
            best_tpl = Some((tid, m.name.trim().to_string(), None));
        }
    }
    for e in MOB_DB {
        let nf = fold_vi(e.name);
        if mob_part.contains(&nf) && nf.len() >= best_len {
            best_len = nf.len();
            best_tpl = Some((e.template_id, e.name.to_string(), Some(e.map_id)));
        }
    }
    let (tid, name, db_map) = best_tpl?;

    let mut resolved_map = db_map;
    if !map_part.is_empty() && !tile_map_names.is_empty() {
        let mut best_map_len = 0usize;
        for (idx, mname) in tile_map_names.iter().enumerate() {
            let mf = fold_vi(mname);
            if mf.len() >= 3 && map_part.contains(&mf) && mf.len() > best_map_len {
                best_map_len = mf.len();
                resolved_map = Some(idx as u16);
            }
        }
    }
    Some((resolved_map?, tid, name))
}

pub fn parse_target_count(folded: &str) -> Option<i64> {
    for kw in ["tieudiet", "danhbai", "giet", "ha"] {
        if let Some(pos) = folded.find(kw) {
            let rest = &folded[pos + kw.len()..];
            let digits: String = rest
                .chars()
                .take_while(|c| c.is_ascii_digit() || *c == '.' || *c == ',')
                .filter(|c| c.is_ascii_digit())
                .collect();
            if let Ok(n) = digits.parse::<i64>() {
                if n > 0 && n <= 100_000 {
                    return Some(n);
                }
            }
        }
    }
    None
}

pub fn parse_picked_gold(folded: &str) -> Option<i64> {
    if folded.contains("phanthuong") || folded.contains("mat") || folded.contains("roi") {
        return None;
    }
    for kw in ["nhanduoc", "nhatduoc", "duoc"] {
        if let Some(pos) = folded.find(kw) {
            let v = parse_gold_need(&folded[pos + kw.len()..]);
            if v > 0 {
                return Some(v);
            }
        }
    }
    None
}

pub fn parse_gold_need(folded: &str) -> i64 {
    let s = match folded.find("phanthuong") {
        Some(idx) if idx > 0 => &folded[..idx],
        _ => folded,
    };
    let slice = match s.find("nhat") {
        Some(idx) => &s[idx..],
        None => s,
    };
    let Some(v_pos) = slice.find("vang") else {
        return 0;
    };
    let before = &slice[..v_pos];
    let (num_part, mult) = if let Some(b) = before.strip_suffix("trieu") {
        (b, 1_000_000i64)
    } else if let Some(b) = before.strip_suffix("tr") {
        (b, 1_000_000i64)
    } else if let Some(b) = before.strip_suffix('k') {
        (b, 1_000i64)
    } else {
        (before, 1i64)
    };
    let digits: String = num_part
        .chars()
        .rev()
        .take_while(|c| c.is_ascii_digit() || *c == '.' || *c == ',')
        .collect::<Vec<_>>()
        .into_iter()
        .rev()
        .collect();
    if digits.is_empty() {
        return 0;
    }
    let plain: String = digits.chars().filter(|c| c.is_ascii_digit()).collect();
    plain.parse::<i64>().unwrap_or(0).saturating_mul(mult)
}

pub fn parse_fraction(raw: &str) -> Option<(i64, i64)> {
    let mut cleaned = String::with_capacity(raw.len());
    let mut in_paren = false;
    for ch in raw.chars() {
        if ch == '(' {
            in_paren = true;
            cleaned.push(' ');
        } else if ch == ')' {
            in_paren = false;
            cleaned.push(' ');
        } else if !in_paren {
            cleaned.push(ch);
        }
    }
    let bytes = cleaned.as_bytes();
    for (i, &b) in bytes.iter().enumerate() {
        if b != b'/' {
            continue;
        }
        let left: String = cleaned[..i]
            .trim_end()
            .chars()
            .rev()
            .take_while(|c| c.is_ascii_digit() || *c == '.' || *c == ',')
            .collect::<Vec<_>>()
            .into_iter()
            .rev()
            .filter(|c| c.is_ascii_digit())
            .collect();
        let right: String = cleaned[i + 1..]
            .trim_start()
            .chars()
            .take_while(|c| c.is_ascii_digit() || *c == '.' || *c == ',')
            .filter(|c| c.is_ascii_digit())
            .collect();
        if let (Ok(a), Ok(b)) = (left.parse::<i64>(), right.parse::<i64>()) {
            if b > 0 {
                return Some((a, b));
            }
        }
    }
    None
}

pub fn parse_int_list_csv(raw: &str) -> Vec<i32> {
    let mut out = Vec::new();
    for tok in raw.split(|c: char| matches!(c, ',' | ';' | '|' | ' ')) {
        if let Ok(v) = tok.trim().parse::<i32>() {
            if !out.contains(&v) {
                out.push(v);
            }
        }
    }
    out
}

pub fn parse_zone_range_list(raw: &str) -> Vec<i8> {
    let s = if raw.trim().is_empty() { "0-14" } else { raw.trim() };
    let mut out = Vec::new();
    for tok in s.split(|c: char| matches!(c, ',' | ';' | '|' | ' ')) {
        let p = tok.trim();
        if p.is_empty() {
            continue;
        }
        if let Some((a, b)) = p.split_once('-') {
            if let (Ok(lo), Ok(hi)) = (a.trim().parse::<i32>(), b.trim().parse::<i32>()) {
                let start = lo.min(hi).max(0);
                let end = lo.max(hi).min(99);
                for z in start..=end {
                    let zi = z as i8;
                    if !out.contains(&zi) {
                        out.push(zi);
                    }
                }
            }
        } else if let Ok(z) = p.parse::<i32>() {
            let zi = z.clamp(0, 99) as i8;
            if !out.contains(&zi) {
                out.push(zi);
            }
        }
    }
    out
}

pub fn pick_spot_map(mode: i32, custom_map_id: i32, gender: i8) -> u16 {
    let g = if (0..=2).contains(&gender) { gender as u16 } else { 0 };
    match mode {
        2 => if custom_map_id >= 0 { custom_map_id as u16 } else { 42 },
        1 => match g { 1 => 7, 2 => 14, _ => 0 },
        _ => 42 + g,
    }
}

pub fn is_gold_item(template_id: i16, item_type: i8) -> bool {
    GOLD_ITEM_IDS.contains(&template_id) || item_type == 9
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn classifies_all_four_daily_quests() {
        assert_eq!(classify_quest(&fold_vi("Nhiệm vụ cấp độ Siêu khó: Hạ 72 Khủng long mẹ. Địa điểm: Thung lũng tre")), QuestKind::Mob);
        assert_eq!(classify_quest(&fold_vi("Nhiệm vụ: Nhặt 1.430.000 vàng. Phần thưởng: 1 ngọc")), QuestKind::Gold);
        assert_eq!(classify_quest(&fold_vi("Nhiệm vụ: Đánh bại 15 người chơi khác")), QuestKind::Kill);
        assert_eq!(classify_quest(&fold_vi("Nhiệm vụ: Hạ tên ăn trộm xuất hiện ở Siêu thị")), QuestKind::Thief);
    }

    #[test]
    fn parses_mob_gold_and_fraction() {
        let mut maps = vec![String::new(); 80];
        maps[2] = "Thung lũng tre".into();
        maps[74] = "Đồi cây Fide".into();
        maps[76] = "Núi đá".into();
        let (mid, tid, name) = parse_mob_from_text("Hạ 72 Khủng long mẹ. Địa điểm: Thung lũng tre", &maps).unwrap();
        assert_eq!((mid, tid), (2, 4));
        assert_eq!(name, "Khủng long mẹ");
        let (mid2, tid2, name2) = parse_mob_from_text("Nhiệm vụ hàng ngày: Hạ 0/25 Lính tai dài tại Đồi cây Fide", &maps).unwrap();
        assert_eq!((mid2, tid2), (74, 52));
        assert_eq!(name2, "Lính tai dài");
        assert_eq!(parse_gold_need(&fold_vi("Nhặt 1.430.000 vàng. Phần thưởng 2 ngọc")), 1_430_000);
        assert_eq!(parse_fraction("Hạ được 13/72 Khủng long mẹ (18%)"), Some((13, 72)));
        assert_eq!(parse_zone_range_list("0-2, 7"), vec![0, 1, 2, 7]);
        assert_eq!(MOB_DB.len(), 67);
    }
}
