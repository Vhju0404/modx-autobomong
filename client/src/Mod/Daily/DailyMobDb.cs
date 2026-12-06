using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Mod.Daily
{
    public readonly struct MobDbEntry
    {
        public readonly string Name;
        public readonly int MapId;
        public readonly int TemplateId;

        public MobDbEntry(string name, int mapId, int templateId)
        {
            Name = name;
            MapId = mapId;
            TemplateId = templateId;
        }
    }

    /// <summary>
    /// Bảng tra cứu 67 quái Bò Mộng + parser thuần chuỗi tiếng Việt, phân số tiến độ, vàng và danh sách khu.
    /// </summary>
    public static class DailyMobDb
    {
        public const int T_NONE = 0;
        public const int T_MOB = 1;
        public const int T_GOLD = 2;
        public const int T_KILL = 3;
        public const int T_THIEF = 4;

        public static readonly string[] TypeName = { "", "Pem quái", "Nhặt vàng", "Hạ người", "Săn ăn trộm" };
        public static readonly string[] TypeKey = { "", "mob", "gold", "kill", "thief" };
        public static readonly string[] LevelFold = { "de", "kho", "sieukho" };
        public static readonly int[] GoldItemIds = { 76, 188, 189, 190 };

        public static readonly MobDbEntry[] Entries = new MobDbEntry[]
        {
            new MobDbEntry("Mộc nhân", 14, 0),
            new MobDbEntry("Khủng long", 1, 1),
            new MobDbEntry("Lợn lòi", 8, 2),
            new MobDbEntry("Quỷ đất", 15, 3),
            new MobDbEntry("Khủng long mẹ", 2, 4),
            new MobDbEntry("Lợn lòi mẹ", 9, 5),
            new MobDbEntry("Quỷ đất mẹ", 16, 6),
            new MobDbEntry("Thằn lằn bay", 3, 7),
            new MobDbEntry("Phi long", 11, 8),
            new MobDbEntry("Quỷ bay", 17, 9),
            new MobDbEntry("Thằn lằn mẹ", 4, 10),
            new MobDbEntry("Phi long mẹ", 12, 11),
            new MobDbEntry("Quỷ bay mẹ", 18, 12),
            new MobDbEntry("Ốc mượn hồn", 5, 13),
            new MobDbEntry("Ốc sên", 13, 14),
            new MobDbEntry("Heo Xayda mẹ", 20, 15),
            new MobDbEntry("Heo rừng", 27, 16),
            new MobDbEntry("Heo da xanh", 31, 17),
            new MobDbEntry("Heo Xayda", 35, 18),
            new MobDbEntry("Heo rừng mẹ", 28, 19),
            new MobDbEntry("Heo xanh mẹ", 32, 20),
            new MobDbEntry("Alien", 36, 21),
            new MobDbEntry("Bulon", 30, 22),
            new MobDbEntry("Ukulele", 34, 23),
            new MobDbEntry("Quỷ mập", 38, 24),
            new MobDbEntry("Tambourine", 29, 25),
            new MobDbEntry("Drum", 33, 26),
            new MobDbEntry("Akkuman", 37, 27),
            new MobDbEntry("Không tặc", 29, 31),
            new MobDbEntry("Quỷ đầu to", 33, 32),
            new MobDbEntry("Quỷ địa ngục", 37, 33),
            new MobDbEntry("Nappa", 68, 39),
            new MobDbEntry("Soldier", 70, 40),
            new MobDbEntry("Appule", 71, 41),
            new MobDbEntry("Raspberry", 71, 42),
            new MobDbEntry("Thằn lằn xanh", 72, 43),
            new MobDbEntry("Quỷ đầu nhọn", 64, 44),
            new MobDbEntry("Quỷ đầu vàng", 63, 45),
            new MobDbEntry("Quỷ da tím", 66, 46),
            new MobDbEntry("Quỷ già", 67, 47),
            new MobDbEntry("Cá sấu", 73, 48),
            new MobDbEntry("Dơi da xanh", 67, 49),
            new MobDbEntry("Quỷ chim", 81, 50),
            new MobDbEntry("Lính đầu trọc", 74, 51),
            new MobDbEntry("Lính tai dài", 76, 52),
            new MobDbEntry("Lính vũ trụ", 77, 53),
            new MobDbEntry("Khỉ lông đen", 82, 54),
            new MobDbEntry("Khỉ giáp sắt", 83, 55),
            new MobDbEntry("Khỉ lông đỏ", 79, 56),
            new MobDbEntry("Khỉ lông vàng", 80, 57),
            new MobDbEntry("Xên con cấp 1", 92, 58),
            new MobDbEntry("Xên con cấp 2", 93, 59),
            new MobDbEntry("Xên con cấp 3", 94, 60),
            new MobDbEntry("Xên con cấp 4", 96, 61),
            new MobDbEntry("Xên con cấp 5", 97, 62),
            new MobDbEntry("Xên con cấp 6", 98, 63),
            new MobDbEntry("Xên con cấp 7", 99, 64),
            new MobDbEntry("Xên con cấp 8", 100, 65),
            new MobDbEntry("Tai tím", 106, 66),
            new MobDbEntry("Abo", 107, 67),
            new MobDbEntry("Kado", 109, 68),
            new MobDbEntry("Da xanh", 110, 69),
            new MobDbEntry("Khỉ lông xanh", 155, 78),
            new MobDbEntry("Taburine Đỏ", 155, 79),
            new MobDbEntry("Ếch mặt đỏ", 166, 86),
            new MobDbEntry("Jinai", 166, 87),
            new MobDbEntry("Máy đo sức mạnh", 42, 94)
        };

        private static readonly Regex GoldNeedRegex = new Regex(@"([0-9][0-9.,]*)(trieu|tr|k)?vang");
        private static readonly Regex FracRegex = new Regex(@"([0-9][0-9.,]*)\s*/\s*([0-9][0-9.,]*)");
        private static readonly Regex ParenPctRegex = new Regex(@"\([^)]*%\)");

        public static string FoldVietnamese(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            var sb = new StringBuilder(raw.Length);
            for (int i = 0; i < raw.Length; i++)
            {
                char ch = StripVietnameseAccent(char.ToLowerInvariant(raw[i]));
                if ((ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9') || ch == '/' || ch == '.' || ch == ',')
                    sb.Append(ch);
            }
            return sb.ToString();
        }

        public static char StripVietnameseAccent(char c)
        {
            switch (c)
            {
                case 'à': case 'á': case 'ạ': case 'ả': case 'ã':
                case 'â': case 'ầ': case 'ấ': case 'ậ': case 'ẩ': case 'ẫ':
                case 'ă': case 'ằ': case 'ắ': case 'ặ': case 'ẳ': case 'ẵ': return 'a';
                case 'è': case 'é': case 'ẹ': case 'ẻ': case 'ẽ':
                case 'ê': case 'ề': case 'ế': case 'ệ': case 'ể': case 'ễ': return 'e';
                case 'ì': case 'í': case 'ị': case 'ỉ': case 'ĩ': return 'i';
                case 'ò': case 'ó': case 'ọ': case 'ỏ': case 'õ':
                case 'ô': case 'ồ': case 'ố': case 'ộ': case 'ổ': case 'ỗ':
                case 'ơ': case 'ờ': case 'ớ': case 'ợ': case 'ở': case 'ỡ': return 'o';
                case 'ù': case 'ú': case 'ụ': case 'ủ': case 'ũ':
                case 'ư': case 'ừ': case 'ứ': case 'ự': case 'ử': case 'ữ': return 'u';
                case 'ỳ': case 'ý': case 'ỵ': case 'ỷ': case 'ỹ': return 'y';
                case 'đ': return 'd';
                default: return c;
            }
        }

        public static int ClassifyQuestText(string folded)
        {
            if (string.IsNullOrEmpty(folded)) return T_NONE;
            int cut = folded.IndexOf("phanthuong", StringComparison.Ordinal);
            string s = cut > 0 ? folded.Substring(0, cut) : folded;
            if (s.Contains("antrom", StringComparison.Ordinal) || s.Contains("tentrom", StringComparison.Ordinal)) return T_THIEF;
            if (s.Contains("diadiem", StringComparison.Ordinal)) return T_MOB;
            if ((s.Contains("nhat", StringComparison.Ordinal) && s.Contains("vang", StringComparison.Ordinal)) || s.Contains("nhatvang", StringComparison.Ordinal)) return T_GOLD;
            if (s.Contains("danhbai", StringComparison.Ordinal) || s.Contains("nguoi", StringComparison.Ordinal)) return T_KILL;
            if (s.Contains("vang", StringComparison.Ordinal)) return T_GOLD;
            if (s.Contains("nhiemvuhangngay", StringComparison.Ordinal) && s.Contains("tai", StringComparison.Ordinal)
                && (s.Contains("ha", StringComparison.Ordinal) || s.Contains("tieudiet", StringComparison.Ordinal))) return T_MOB;
            return T_NONE;
        }

        public static long ParseGoldNumber(string numRaw, string unit)
        {
            string s = (numRaw ?? "").Trim();
            if (s.Length == 0) return 0;
            if (unit == "trieu" || unit == "tr" || unit == "k")
            {
                long mult = unit == "k" ? 1000L : 1000000L;
                int sepIdx = System.Math.Max(s.LastIndexOf('.'), s.LastIndexOf(','));
                int fracDigits = sepIdx >= 0 ? (s.Length - sepIdx - 1) : 0;
                if (sepIdx > 0 && fracDigits >= 1 && fracDigits <= 2)
                {
                    string norm = s.Substring(0, sepIdx).Replace(".", "").Replace(",", "") + "." + s.Substring(sepIdx + 1);
                    if (double.TryParse(norm, NumberStyles.Float, CultureInfo.InvariantCulture, out double dv))
                        return (long)System.Math.Round(dv * mult);
                }
                return long.TryParse(s.Replace(".", "").Replace(",", ""), out long lv) ? lv * mult : 0L;
            }
            return long.TryParse(s.Replace(".", "").Replace(",", ""), out long plain) ? plain : 0L;
        }

        public static long ParseGoldNeed(string folded)
        {
            if (string.IsNullOrEmpty(folded)) return 0;
            int cut = folded.IndexOf("phanthuong", StringComparison.Ordinal);
            string s = cut > 0 ? folded.Substring(0, cut) : folded;
            int at = s.IndexOf("nhat", StringComparison.Ordinal);
            Match m = at >= 0 ? GoldNeedRegex.Match(s.Substring(at)) : GoldNeedRegex.Match(s);
            if (!m.Success) m = GoldNeedRegex.Match(s);
            return m.Success ? ParseGoldNumber(m.Groups[1].Value, m.Groups[2].Value) : 0L;
        }

        public static long[] ParseFraction(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return null;
            string clean = ParenPctRegex.Replace(raw, " ");
            string low = clean.ToLowerInvariant();
            Match m = null;
            int at = low.IndexOf("được", StringComparison.Ordinal);
            if (at < 0) at = low.IndexOf("duoc", StringComparison.Ordinal);
            if (at >= 0)
            {
                m = FracRegex.Match(clean.Substring(at));
                if (!m.Success) m = null;
            }
            if (m == null)
            {
                m = FracRegex.Match(clean);
                if (!m.Success) return null;
            }
            if (long.TryParse(m.Groups[1].Value.Replace(".", "").Replace(",", ""), out long a) &&
                long.TryParse(m.Groups[2].Value.Replace(".", "").Replace(",", ""), out long b))
                return new[] { a, b };
            return null;
        }

        public static int[] ParseIntListCsv(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return Array.Empty<int>();
            string[] parts = raw.Split(new[] { ',', ';', '|', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var list = new List<int>();
            for (int i = 0; i < parts.Length; i++)
                if (int.TryParse(parts[i].Trim(), out int v) && !list.Contains(v)) list.Add(v);
            return list.ToArray();
        }

        public static int[] ParseZoneRangeList(string raw)
        {
            string s = string.IsNullOrEmpty(raw) ? "0-14" : raw.Trim();
            string[] parts = s.Split(new[] { ',', ';', '|', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var list = new List<int>();
            for (int i = 0; i < parts.Length; i++)
            {
                string p = parts[i].Trim();
                int dash = p.IndexOf('-');
                if (dash > 0 && int.TryParse(p.Substring(0, dash).Trim(), out int a) && int.TryParse(p.Substring(dash + 1).Trim(), out int b))
                {
                    int lo = System.Math.Min(a, b);
                    int hi = System.Math.Min(99, System.Math.Max(a, b));
                    for (int z = lo; z <= hi; z++)
                        if (!list.Contains(z)) list.Add(z);
                }
                else if (int.TryParse(p, out int single) && !list.Contains(single))
                {
                    list.Add(single);
                }
            }
            return list.ToArray();
        }

        public static bool IsGoldTemplate(ItemTemplate t)
        {
            if (t == null) return false;
            for (int i = 0; i < GoldItemIds.Length; i++)
                if (t.id == GoldItemIds[i]) return true;
            if (t.type == 9) return true;
            string n = (t.name ?? "").ToLowerInvariant().Trim();
            return n == "vàng" || n == "vang";
        }

        public static int PickSpotMap(int mode, int customMapId, int gender)
        {
            if (mode == 2) return customMapId >= 0 ? customMapId : 42;
            if (mode == 1) return gender == 1 ? 7 : (gender == 2 ? 14 : 0);
            return 42 + gender;
        }
    }
}
