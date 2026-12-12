using System;
using System.Collections.Generic;
using System.Linq;

namespace RevitGradingTool
{
    // 樓層檢查：學生把某一層的名稱打錯（例如 FL3 打成 3F），或高程畫錯（例如 FL3 打成 6800）時，
    // 先把學生的模型換算成「樓層名稱、高程都正確」的樣子，其他錯誤再照常比對：
    //   1. 名稱錯：只提醒、不扣分（Notices）；這一層的構件改用標準模型的樓層名稱（樓層篩選、樓梯的底部／頂部樓層才對得起來）
    //   2. 高程錯：每個樓層算一個錯誤；那一層的構件、上下相連的牆高、柱、樓梯換算回正確的高度（不會變成上百個錯誤）
    // 樓層配對：名稱相同的先配；其餘的扣掉整棟偏移後，用高程最接近的配；名稱全部對不上而且樓層數一樣時，依高度順序配。
    // 整棟一起偏移（±0 設錯、所有樓層一起高或低）不算樓層錯誤，交給原本的整棟偏移校正。
    // 舊快照沒有樓層資料時不做這項檢查。
    public static class LevelCheck
    {
        public const string CategoryKey = "OST_Levels";
        public const string CategoryName = "樓層";
        private const double TopMatchTolerance = 30.0;   // 牆頂、柱頂對到某個樓層的容許誤差（mm）
        private const double MaxRenameGap = 1000.0;      // 名稱不同的樓層，高程差多少以內還算同一層（mm）
        private const string StairBase = "底部樓層";
        private const string StairTop = "頂部樓層";

        public static ModelSnapshot Normalize(ModelSnapshot standard, ModelSnapshot student, double tolerance,
            out List<CompareError> levelErrors)
        {
            levelErrors = new List<CompareError>();
            var a = Analyze(standard, student, tolerance);
            if (a == null || (a.Rename.Count == 0 && a.Delta.Count == 0)) return student;
            var pairs = a.Pairs;
            var rename = a.Rename;
            var delta = a.Delta;

            Func<string, string> map = n => n != null && rename.ContainsKey(n) ? rename[n] : n;
            Func<string, double> dOf = n => n != null && delta.ContainsKey(n) ? delta[n] : 0.0;

            // 學生模型裡「構件座標 - 樓層高程」的基準差：取牆底和所在樓層高程最常見的差
            double frame = FrameShift(student);
            var mappedLevels = student.Levels
                .Select(l => new LevelSnapshot { Id = l.Id, Name = map(l.Name), Elevation = l.Elevation }).ToList();
            var namedLevels = mappedLevels.Where(l => !string.IsNullOrEmpty(l.Name)).ToList();
            Func<double, string> levelAt = z =>
            {
                var hit = namedLevels.OrderBy(l => Math.Abs(l.Elevation + frame - z)).FirstOrDefault();
                return hit != null && Math.Abs(hit.Elevation + frame - z) <= TopMatchTolerance ? hit.Name : null;
            };

            var shiftedCount = new Dictionary<string, int>();   // 標準樓層名稱 → 換算高度的構件數
            var normalized = new ModelSnapshot { ModelName = student.ModelName, Levels = mappedLevels };
            foreach (var e in student.Elements)
            {
                string level = map(e.Level);
                string stairBase = null, stairTop = null, rawBase = null, rawTop = null;
                bool isStair = e.CategoryKey == "OST_Stairs" && e.Texts != null;
                if (isStair)
                {
                    e.Texts.TryGetValue(StairBase, out rawBase);
                    e.Texts.TryGetValue(StairTop, out rawTop);
                    stairBase = map(rawBase);
                    stairTop = map(rawTop);
                }
                bool renamed = level != e.Level || stairBase != rawBase || stairTop != rawTop;

                string baseLevel = level, topLevel = null;
                double db = dOf(baseLevel);
                double shift = db;           // 位置（Z）要扣掉的高度
                double heightChange = 0;     // 高度要扣掉的長度（上面接的樓層和下面的樓層差的高度）
                double h;

                if (e.CategoryKey == "OST_Walls" && e.Nums != null && e.Nums.TryGetValue("牆高", out h))
                {
                    // 牆的位置是牆底：牆頂接到某個樓層時，牆高跟著那個樓層變；
                    // 牆頂沒有接到樓層（固定高度的矮牆、女兒牆）就整面跟著牆底移動，牆高不變
                    topLevel = levelAt(e.Z + h);
                    heightChange = topLevel != null ? dOf(topLevel) - db : 0;
                }
                else if (e.CategoryKey == "OST_StructuralColumns" && baseLevel != null &&
                         namedLevels.Any(l => l.Name == baseLevel))
                {
                    // 柱的位置是中心：柱底跟著所在樓層、柱頂跟著上面的樓層，中心移動兩者的一半
                    double baseZ = namedLevels.First(l => l.Name == baseLevel).Elevation + frame;
                    topLevel = levelAt(2 * e.Z - baseZ);
                    shift = topLevel != null ? (db + dOf(topLevel)) / 2 : db;
                }
                else if (isStair)
                {
                    // 樓梯：從底部樓層到頂部樓層，總高度變了，級高跟著變
                    if (stairBase != null) { baseLevel = stairBase; db = dOf(stairBase); }
                    topLevel = stairTop;
                    shift = stairTop != null ? (db + dOf(stairTop)) / 2 : db;
                    heightChange = stairTop != null ? dOf(stairTop) - db : 0;
                }

                bool shifted = Math.Abs(shift) > 1e-6 || Math.Abs(heightChange) > 1e-6;
                if (!shifted && !renamed)
                {
                    normalized.Elements.Add(e);
                    continue;
                }

                var c = Copy(e);
                c.Level = level;
                if (isStair)
                {
                    if (stairBase != null) c.Texts[StairBase] = stairBase;
                    if (stairTop != null) c.Texts[StairTop] = stairTop;
                }
                if (shifted)
                {
                    c.Z -= shift;
                    if (e.IsLinear || e.StartZ != 0 || e.EndZ != 0) { c.StartZ -= db; c.EndZ -= db; }
                    if (e.BoxMinZ != 0 || e.BoxMaxZ != 0) { c.BoxMinZ -= shift; c.BoxMaxZ -= shift; }
                    if (Math.Abs(heightChange) > 1e-6)
                    {
                        double oldHeight = 0;
                        if (e.CategoryKey == "OST_Walls" && c.Nums.TryGetValue("牆高", out oldHeight))
                            c.Nums["牆高"] = oldHeight - heightChange;
                        double risers, riser;
                        if (isStair && c.Nums.TryGetValue("實際階數", out risers) && risers > 0 &&
                            c.Nums.TryGetValue("級高", out riser))
                        {
                            oldHeight = riser * risers;
                            c.Nums["級高"] = riser - heightChange / risers;
                        }
                        double v;
                        if (oldHeight > 0 && c.Nums.TryGetValue("體積", out v))
                            c.Nums["體積"] = v * (oldHeight - heightChange) / oldHeight;
                        if (c.Nums.TryGetValue("外框高", out v))
                            c.Nums["外框高"] = v - heightChange;
                    }
                    foreach (var n in new[] { baseLevel, topLevel }.Where(n => n != null && delta.ContainsKey(n)).Distinct())
                        Count(shiftedCount, n);
                }
                normalized.Elements.Add(c);
            }

            // 高程畫錯的樓層：每層一個錯誤（屬性錯誤）。名稱錯只提醒，見 Notices
            foreach (var p in pairs)
            {
                if (!delta.ContainsKey(p.Std.Name)) continue;
                double d = delta[p.Std.Name];
                levelErrors.Add(NewError(standard, p, d, "樓層高程",
                        "【樓層】" + p.Std.Name + " 的高程應為 " + Math.Round(p.Std.Elevation) + " mm，學生的是 " +
                        Math.Round(p.Std.Elevation + d) + " mm（" + (d > 0 ? "高了 " : "低了 ") + Math.Round(Math.Abs(d)) +
                        " mm）；這一層和上下相連的 " + Get(shiftedCount, p.Std.Name) +
                        " 個構件已依學生的樓層高程換算後再比對，不另外算錯"));
            }
            return normalized;
        }

        // 提醒（不扣分）：樓層名稱和標準不同（例如 FL3 打成 3F）。這一層的構件已經對應到標準的樓層比對，不影響其他錯誤
        public static List<string> Notices(ModelSnapshot standard, ModelSnapshot student)
        {
            var notes = new List<string>();
            var a = Analyze(standard, student, ComparisonEngine.EffectiveTolerances.Height);
            if (a == null || a.Rename.Count == 0) return notes;
            foreach (var p in a.Pairs.Where(p => !SameName(p.Std.Name, p.Stu.Name)))
            {
                int n = student.Elements.Count(e => e.Level == p.Stu.Name ||
                    (e.Texts != null && ((e.Texts.ContainsKey(StairBase) && e.Texts[StairBase] == p.Stu.Name) ||
                                         (e.Texts.ContainsKey(StairTop) && e.Texts[StairTop] == p.Stu.Name))));
                notes.Add("提醒（不扣分）：樓層名稱應為「" + p.Std.Name + "」，學生的是「" + p.Stu.Name + "」" +
                          (a.Delta.ContainsKey(p.Std.Name) ? "" : "（高程相同）") +
                          "；這一層的 " + n + " 個構件已對應到「" + p.Std.Name + "」比對");
            }
            return notes;
        }

        // 樓層配對結果：名稱不同的（學生名稱 → 標準名稱）、高程不同的（標準名稱 → 多出來的高度，已扣掉整棟偏移）
        private class Analysis
        {
            public List<LevelPair> Pairs;
            public Dictionary<string, string> Rename = new Dictionary<string, string>();
            public Dictionary<string, double> Delta = new Dictionary<string, double>();
        }

        private static Analysis Analyze(ModelSnapshot standard, ModelSnapshot student, double tolerance)
        {
            if (standard?.Levels == null || student?.Levels == null || standard.Levels.Count == 0 ||
                student.Levels.Count == 0 || student.Elements == null)
                return null;
            var pairs = MatchLevels(Distinct(standard.Levels), Distinct(student.Levels));
            if (pairs.Count == 0) return null;
            double reference = Reference(pairs);
            var a = new Analysis { Pairs = pairs };
            foreach (var p in pairs)
            {
                if (!SameName(p.Std.Name, p.Stu.Name)) a.Rename[p.Stu.Name] = p.Std.Name;
                double d = p.Stu.Elevation - p.Std.Elevation - reference;
                if (Math.Abs(d) > tolerance) a.Delta[p.Std.Name] = d;
            }
            return a;
        }

        private static CompareError NewError(ModelSnapshot standard, LevelPair p, double d, string key, string detail)
        {
            var onLevel = standard.Elements.Where(x => x.Level == p.Std.Name).ToList();
            double cx = onLevel.Count > 0 ? onLevel.Average(x => x.X) : 0;
            double cy = onLevel.Count > 0 ? onLevel.Average(x => x.Y) : 0;
            return new CompareError
            {
                Type = ErrorType.WrongAttr,
                Category = CategoryName,
                CategoryKey = CategoryKey,
                Level = p.Std.Name,
                X = cx, Y = cy, Z = p.Std.Elevation,
                StudentX = cx, StudentY = cy, StudentZ = p.Std.Elevation + d,
                RawStudentX = cx, RawStudentY = cy, RawStudentZ = p.Stu.Elevation,
                StdElementId = p.Std.Id,
                StuElementId = p.Stu.Id,
                FamilyName = "",
                FamilyType = p.Std.Name,
                Group = ComparisonEngine.GroupOf(CategoryKey),
                DiffKeys = new List<string> { key },
                Detail = detail
            };
        }

        private class LevelPair
        {
            public LevelSnapshot Std;
            public LevelSnapshot Stu;
            public double Diff => Stu.Elevation - Std.Elevation;
            public LevelPair(LevelSnapshot std, LevelSnapshot stu) { Std = std; Stu = stu; }
        }

        private static bool SameName(string a, string b) => (a ?? "").Trim() == (b ?? "").Trim();

        private static List<LevelSnapshot> Distinct(List<LevelSnapshot> levels) =>
            levels.Where(l => !string.IsNullOrWhiteSpace(l.Name)).GroupBy(l => l.Name.Trim()).Select(g => g.First()).ToList();

        // 樓層配對：同名的先配；其餘的扣掉整棟偏移後用高程最接近的配；名稱全部對不上而且樓層數一樣時依高度順序配
        private static List<LevelPair> MatchLevels(List<LevelSnapshot> std, List<LevelSnapshot> stu)
        {
            var pairs = new List<LevelPair>();
            var stuLeft = new List<LevelSnapshot>(stu);
            var stdLeft = new List<LevelSnapshot>();
            foreach (var s in std.OrderBy(l => l.Elevation))
            {
                var t = stuLeft.FirstOrDefault(x => SameName(x.Name, s.Name));
                if (t != null) { pairs.Add(new LevelPair(s, t)); stuLeft.Remove(t); }
                else stdLeft.Add(s);
            }
            if (stdLeft.Count > 0 && stuLeft.Count > 0)
            {
                if (pairs.Count == 0)
                {
                    if (stdLeft.Count == stuLeft.Count)
                    {
                        var a = stdLeft.OrderBy(l => l.Elevation).ToList();
                        var b = stuLeft.OrderBy(l => l.Elevation).ToList();
                        for (int i = 0; i < a.Count; i++) pairs.Add(new LevelPair(a[i], b[i]));
                    }
                }
                else
                {
                    double reference = Reference(pairs);
                    var candidates = (from s in stdLeft
                                      from t in stuLeft
                                      let gap = Math.Abs(t.Elevation - reference - s.Elevation)
                                      where gap <= MaxRenameGap
                                      orderby gap
                                      select new LevelPair(s, t)).ToList();
                    foreach (var c in candidates)
                    {
                        if (!stdLeft.Contains(c.Std) || !stuLeft.Contains(c.Stu)) continue;
                        pairs.Add(c);
                        stdLeft.Remove(c.Std);
                        stuLeft.Remove(c.Stu);
                    }
                }
            }
            return pairs.OrderBy(p => p.Std.Elevation).ToList();
        }

        // 整棟的偏移：最多樓層共同的高程差（一樣多時取最低的樓層），其他樓層都跟它比
        private static double Reference(List<LevelPair> pairs) =>
            pairs.GroupBy(p => Math.Round(p.Diff))
                .OrderByDescending(g => g.Count()).ThenBy(g => g.Min(p => p.Std.Elevation))
                .First().Average(p => p.Diff);

        private static double FrameShift(ModelSnapshot s)
        {
            var elev = new Dictionary<string, double>();
            foreach (var l in s.Levels)
                if (!string.IsNullOrEmpty(l.Name) && !elev.ContainsKey(l.Name)) elev[l.Name] = l.Elevation;
            var diffs = s.Elements
                .Where(e => e.CategoryKey == "OST_Walls" && e.Level != null && elev.ContainsKey(e.Level))
                .Select(e => Math.Round(e.Z - elev[e.Level])).ToList();
            if (diffs.Count == 0) return 0;
            return diffs.GroupBy(d => d).OrderByDescending(g => g.Count()).First().Key;
        }

        private static void Count(Dictionary<string, int> counts, string key)
        {
            int n;
            counts.TryGetValue(key, out n);
            counts[key] = n + 1;
        }

        private static int Get(Dictionary<string, int> counts, string key)
        {
            int n;
            return counts.TryGetValue(key, out n) ? n : 0;
        }

        private static ElementSnapshot Copy(ElementSnapshot e) => new ElementSnapshot
        {
            Id = e.Id, UniqueId = e.UniqueId, Category = e.Category, CategoryKey = e.CategoryKey,
            X = e.X, Y = e.Y, Z = e.Z, FamilyName = e.FamilyName, FamilyType = e.FamilyType,
            Material = e.Material, MaterialSig = e.MaterialSig, Width = e.Width, Height = e.Height, Depth = e.Depth,
            Rotation = e.Rotation, IsLinear = e.IsLinear, Level = e.Level, HostId = e.HostId,
            StartX = e.StartX, StartY = e.StartY, StartZ = e.StartZ, EndX = e.EndX, EndY = e.EndY, EndZ = e.EndZ,
            BoxMinX = e.BoxMinX, BoxMinY = e.BoxMinY, BoxMinZ = e.BoxMinZ,
            BoxMaxX = e.BoxMaxX, BoxMaxY = e.BoxMaxY, BoxMaxZ = e.BoxMaxZ,
            Nums = e.Nums != null ? new Dictionary<string, double>(e.Nums) : new Dictionary<string, double>(),
            Texts = e.Texts != null ? new Dictionary<string, string>(e.Texts) : new Dictionary<string, string>()
        };
    }
}
