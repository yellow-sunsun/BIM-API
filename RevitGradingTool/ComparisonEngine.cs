using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace RevitGradingTool
{
    public enum ErrorType
    {
        Missing,
        Extra,
        WrongAttr,
        WrongRotation,
        WrongPosition
    }

    public class CompareError
    {
        public ErrorType Type { get; set; }
        public string Category { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public double Z { get; set; }
        public double StudentX { get; set; }
        public double StudentY { get; set; }
        public double StudentZ { get; set; }
        public string Detail { get; set; }

        public string Level { get; set; }          // 錯誤所在樓層
        public long StdElementId { get; set; }     // 標準模型中的元件 Id（0 = 沒有，例如多餘構件）
        public long StuElementId { get; set; }     // 學生模型中的元件 Id（0 = 沒有，例如缺少構件）
        // 學生模型的原始座標（未經偏移校正），在學生模型裡定位錯誤用
        public double RawStudentX { get; set; }
        public double RawStudentY { get; set; }
        public double RawStudentZ { get; set; }

        public string CategoryKey { get; set; }    // 類別代碼（例如 OST_PlumbingFixtures）
        public string FamilyName { get; set; }
        public string FamilyType { get; set; }
        public string Group { get; set; }          // 類別分組（結構 / 建築 / 樓梯扶手…），面板篩選用

        // 合併成這個錯誤的其他構件（例如一起被移動的牆和門），標色時一併標出
        public List<CompareError> Related { get; set; } = new List<CompareError>();

        public long HostId { get; set; }           // 構件依附的主體 Id（缺少的用標準模型的、多餘的用學生模型的）
        public List<string> DiffKeys { get; set; } = new List<string>();   // 屬性錯誤中不同的項目（類型、級高、扶手高度…）

        // 錯誤的大小（mm）：位置偏移 = 偏移距離；屬性錯誤 = 只有數值不同時，差最多的那一項。
        // 評分時用來分出「些微錯誤」；NaN = 不是量得出大小的差異（類型、材質、缺少、多餘、旋轉…）
        public double Magnitude { get; set; } = double.NaN;

    }

    public class ComparisonEngine
    {
        public const string ALL_FLOORS = "\u5168\u90e8\u6a13\u5c64";

        // 容許誤差：預設值就是原本寫死的數字；助教在面板「容差設定」修改後換成新的設定
        public static ToleranceSettings Tolerances
        {
            get { return _tolerances; }
            set { _tolerances = value ?? new ToleranceSettings(); _effective = _tolerances.Effective(); }
        }
        private static ToleranceSettings _tolerances = new ToleranceSettings();
        // 比對時實際用的容差：設成 0 的項目用 0.01（座標換算的浮點誤差不算錯）
        private static ToleranceSettings _effective = _tolerances.Effective();
        private static ToleranceSettings T => _effective;
        public static ToleranceSettings EffectiveTolerances => _effective;
        // 整棟偏移校正的格子大小至少用系統建議值：容差設成 0 也找得到整棟偏移
        private static readonly ToleranceSettings SystemDefault = new ToleranceSettings();

        // 比對範圍：這一階段不評分的構件（地形、車道…）兩邊都不比對；每個標準模型各一份，由面板設定
        public static ComparisonScope Scope { get; set; } = new ComparisonScope();
        public const string ALL_GROUPS = "\u5168\u90e8\u985e\u5225";
        public static readonly string[] Groups = { "\u5efa\u7bc9", "\u7d50\u69cb", "\u6a5f\u68b0", "\u96fb\u6c23", "\u914d\u7ba1", "\u57fa\u790e\u7d50\u69cb" };

        private class XYZOffset
        {
            public double X, Y, Z;
        }

        // 提醒（不扣分）：樓層名稱打錯、門窗開向不同等。每次 Compare 重新產生
        public List<string> Notices { get; } = new List<string>();

        public List<CompareError> Compare(ModelSnapshot standard, ModelSnapshot student,
            string selectedFloor = ALL_FLOORS,
            Dictionary<string, (double MinZ, double MaxZ)> floorRanges = null)
        {
            var errors = new List<CompareError>();
            var matched = new HashSet<int>();

            Notices.Clear();
            Notices.AddRange(LevelCheck.Notices(standard, student));

            // 樓層：學生某一層的名稱打錯或高程畫錯時，每層只報一個錯，
            // 並把學生的構件換算成樓層名稱、高程都正確的樣子，再比對其他錯誤
            List<CompareError> levelErrors;
            student = LevelCheck.Normalize(standard, student, T.Height, out levelErrors);

            // 比對範圍：排除這一階段不評分的構件（不顯示錯誤、不扣分）
            if (Scope != null && !Scope.IsEmpty)
            {
                ModelSnapshot scopedStd, scopedStu;
                Scope.Apply(standard, student, out scopedStd, out scopedStu);
                standard = scopedStd;
                student = scopedStu;
            }

            // 樓層篩選
            var floorSet = FloorsOf(selectedFloor, floorRanges, standard.Levels);
            var stdElements = FilterByFloor(standard.Elements, floorSet);
            var stuElements = FilterByFloor(student.Elements, floorSet);

            var filteredStd = new ModelSnapshot { ModelName = standard.ModelName, Elements = stdElements };
            var filteredStu = new ModelSnapshot { ModelName = student.ModelName, Elements = stuElements };

            var stdById = new Dictionary<long, ElementSnapshot>();
            foreach (var el in filteredStd.Elements)
                if (!stdById.ContainsKey(el.Id)) stdById[el.Id] = el;

            XYZOffset offset = CalcOffset(filteredStd, filteredStu);

            ModelSnapshot correctedStudent = ApplyOffset(filteredStu, offset);

            // 配對分三輪，每一輪對全部構件做完才進下一輪：
            //   1. 族群、類型相同，而且方向相同（線型構件如牆、梁：平行才算）
            //   2. 族群、類型相同（方向不同 → 旋轉錯誤）
            //   3. 任何類型，方向相同（類型錯誤）
            //   4. 任何類型、任何方向
            // 第 3、4 輪分開：不然一面直向的牆會先搶走旁邊橫向的短牆（算成旋轉錯誤），那面短牆自己反而變成缺少
            // 若逐一處理，被移走的牆會先搶走旁邊別的牆（另一種女兒牆、或垂直相接被拉長的同類型牆），
            // 一個錯誤會變成好幾個
            // 每一輪內，先配沒有依附主體的構件（樓梯、牆…），再配依附在主體上的（扶手、門窗…）：
            // 依附構件有好幾個一樣近的候選時（例如整座樓梯原地重複建立，兩座樓梯各帶一支一樣的扶手），
            // 優先選「主體跟標準模型配到同一個」的那個，扶手才會跟著它的樓梯配，結果不受建模順序影響
            var matchOf = new int[filteredStd.Elements.Count];
            for (int i = 0; i < matchOf.Length; i++) matchOf[i] = -1;
            var stuIdOfStd = new Dictionary<long, long>();   // 標準模型元件 Id → 配到的學生元件 Id
            for (int pass = 0; pass < 4; pass++)
            {
                foreach (bool hostedRound in new[] { false, true })
                {
                    for (int i = 0; i < matchOf.Length; i++)
                    {
                        var t = filteredStd.Elements[i];
                        if (matchOf[i] >= 0 || (t.HostId != 0) != hostedRound) continue;
                        long preferHost = t.HostId != 0 && stuIdOfStd.TryGetValue(t.HostId, out var h) ? h : 0;
                        matchOf[i] = FindClosest(t, correctedStudent.Elements, matched, pass, preferHost);
                        if (matchOf[i] < 0) continue;
                        matched.Add(matchOf[i]);
                        if (!stuIdOfStd.ContainsKey(t.Id)) stuIdOfStd[t.Id] = correctedStudent.Elements[matchOf[i]].Id;
                    }
                }
            }

            for (int i = 0; i < filteredStd.Elements.Count; i++)
            {
                var stdEl = filteredStd.Elements[i];
                int foundIdx = matchOf[i];

                if (foundIdx == -1)
                {
                    errors.Add(Info(new CompareError
                    {
                        Type = ErrorType.Missing,
                        Category = stdEl.Category,
                        X = stdEl.X,
                        Y = stdEl.Y,
                        Z = stdEl.Z,
                        StudentX = stdEl.X,
                        StudentY = stdEl.Y,
                        StudentZ = stdEl.Z,
                        Level = stdEl.Level,
                        StdElementId = stdEl.Id,
                        RawStudentX = stdEl.X - offset.X,
                        RawStudentY = stdEl.Y - offset.Y,
                        RawStudentZ = stdEl.Z - offset.Z,
                        Detail = $"\u9019\u88e1\u61c9\u8a72\u6709\u4e00\u500b\u3010{stdEl.Category}\u3011({Describe(stdEl)})\uff0c\u4f46\u5b78\u751f\u6a21\u578b\u4e2d\u627e\u4e0d\u5230"
                    }, stdEl));
                    continue;
                }

                var stuEl = correctedStudent.Elements[foundIdx];
                var rawEl = filteredStu.Elements[foundIdx];

                var attrErrors = CheckAttributes(stdEl, stuEl, out var diffKeys, out var attrMagnitude);
                if (attrErrors.Count > 0)
                {
                    errors.Add(Info(new CompareError
                    {
                        Type = ErrorType.WrongAttr,
                        Category = stdEl.Category,
                        X = stdEl.X,
                        Y = stdEl.Y,
                        Z = stdEl.Z,
                        StudentX = stuEl.X,
                        StudentY = stuEl.Y,
                        StudentZ = stuEl.Z,
                        Level = stdEl.Level,
                        StdElementId = stdEl.Id,
                        StuElementId = rawEl.Id,
                        RawStudentX = rawEl.X,
                        RawStudentY = rawEl.Y,
                        RawStudentZ = rawEl.Z,
                        Detail = string.Join("\uff1b", attrErrors),
                        DiffKeys = diffKeys,
                        Magnitude = attrMagnitude
                    }, stdEl));
                }

                // 方向：門窗比「開門方向」（轉 180 度再內外、左右都翻轉，外觀完全一樣，不算錯）；
                // 只差內外或左右翻轉 → 提醒、不扣分。柱換了類型時只算類型錯誤，不另算旋轉
                string flipNote;
                bool rotationWrong = OrientationDiffers(stdEl, stuEl, out flipNote);
                if (flipNote != null)
                    Notices.Add("\u63d0\u9192\uff08\u4e0d\u6263\u5206\uff09\uff1a\u3010" + stdEl.Category + "\u3011" + (stdEl.Level ?? "") + " " +
                                stdEl.FamilyType + "\uff08\u5143\u4ef6ID \u6a19\u6e96 " + stdEl.Id + " \u2192 " + rawEl.Id + "\uff09\u958b\u5411\u548c\u6a19\u6e96\u4e0d\u540c\uff1a" + flipNote);
                if (rotationWrong)
                {
                    errors.Add(Info(new CompareError
                    {
                        Type = ErrorType.WrongRotation,
                        Category = stdEl.Category,
                        X = stdEl.X,
                        Y = stdEl.Y,
                        Z = stdEl.Z,
                        StudentX = stuEl.X,
                        StudentY = stuEl.Y,
                        StudentZ = stuEl.Z,
                        Level = stdEl.Level,
                        StdElementId = stdEl.Id,
                        StuElementId = rawEl.Id,
                        RawStudentX = rawEl.X,
                        RawStudentY = rawEl.Y,
                        RawStudentZ = rawEl.Z,
                        Detail = $"\u65cb\u8f49\u89d2\u5ea6\u61c9\u70ba {stdEl.Rotation:F1}\u00b0\uff0c\u5b78\u751f\u7684\u662f {stuEl.Rotation:F1}\u00b0"
                    }, stdEl));
                }
            }

            for (int j = 0; j < correctedStudent.Elements.Count; j++)
            {
                if (matched.Contains(j)) continue;
                var stuEl = correctedStudent.Elements[j];
                var rawEl = filteredStu.Elements[j];
                errors.Add(Info(new CompareError
                {
                    Type = ErrorType.Extra,
                    Category = stuEl.Category,
                    X = stuEl.X,
                    Y = stuEl.Y,
                    Z = stuEl.Z,
                    StudentX = stuEl.X,
                    StudentY = stuEl.Y,
                    StudentZ = stuEl.Z,
                    Level = rawEl.Level,
                    StuElementId = rawEl.Id,
                    RawStudentX = rawEl.X,
                    RawStudentY = rawEl.Y,
                    RawStudentZ = rawEl.Z,
                    Detail = $"\u9019\u500b\u3010{stuEl.Category}\u3011({Describe(stuEl)})\u662f\u591a\u9918\u7684\uff0c\u6a19\u6e96\u6a21\u578b\u6c92\u6709"
                }, stuEl));
            }

            // 同一個構件「標準有、學生沒有」＋「附近多一個」：其實是放錯位置
            var stuById = new Dictionary<long, ElementSnapshot>();
            foreach (var el in filteredStu.Elements)
                if (!stuById.ContainsKey(el.Id)) stuById[el.Id] = el;

            var missingErrors = errors.FindAll(e => e.Type == ErrorType.Missing);
            var extraErrors = errors.FindAll(e => e.Type == ErrorType.Extra);
            var toRemove = new List<CompareError>();
            var toAdd = new List<CompareError>();

            // 先列出所有可能的配對（缺少 × 多餘），再從最像的開始配：同類型、方向相同、距離近的優先。
            // 逐一處理時先處理到的構件會搶走別人的（例如同一面牆上兩扇門跟著隔間牆一起移動，一扇被另一扇搶走後變成缺少）
            var removed = new HashSet<CompareError>();
            var duplicates = DuplicateExtras(extraErrors, filteredStu.Elements, stuById);
            var candidates = new List<(CompareError Missing, CompareError Extra, double Dist, double Cost)>();
            foreach (var missing in missingErrors)
            {
                // 原本的 6 個類別：同類別、1.5m 內就配對（同類型的優先）。
                // 其他構件（衛浴、設備、樓梯…）：族群與類型都要相同才配對，範圍放寬到 3m，
                // 避免「少一個馬桶、多一個洗手台」被當成「馬桶放錯位置」
                bool legacy = IsLegacy(KeyOf(missing));
                double radius = legacy ? LEGACY_PAIR_RADIUS : 3000.0;
                stdById.TryGetValue(missing.StdElementId, out var ms);
                foreach (var extra in extraErrors)
                {
                    if (KeyOf(extra) != KeyOf(missing)) continue;
                    if (duplicates.Contains(extra)) continue;
                    bool sameFamily = SameFamilyName(extra.FamilyName, missing.FamilyName);
                    bool sameType = sameFamily && SameTypeName(extra.FamilyType, missing.FamilyType);

                    double dist = Math.Sqrt(
                        Math.Pow(extra.X - missing.X, 2) +
                        Math.Pow(extra.Y - missing.Y, 2) +
                        Math.Pow(extra.Z - missing.Z, 2));

                    // 其他構件：同族群、換了類型（例如浴缸 1230 x 720 換成 600 x 1280）1m 內，
                    // 或換了族群（例如小廚房 small 換成 medium）60cm 內，都算同一個構件放錯類型（1 個類型錯誤），不算缺少＋多餘
                    if (!legacy && !ShapedPair(missing, extra, stdById, stuById) && !sameType &&
                        !(sameFamily && dist < 1000.0) && !(dist < 600.0))
                        continue;

                    // 線型構件（梁、牆）畫短或畫長：中點沿軸移動很多，但仍在同一直線上、彼此重疊 → 也是同一個構件
                    bool sameLine = false;
                    if (ms != null && TryAxis(ms, out double ax, out double ay, out double alen) && sameType)
                    {
                        double ddx = extra.X - missing.X, ddy = extra.Y - missing.Y;
                        sameLine = Math.Abs(ddx * ay - ddy * ax) < 500.0 && Math.Abs(extra.Z - missing.Z) < 500.0 &&
                                   Math.Abs(ddx * ax + ddy * ay) < alen;
                    }

                    // 手畫的內建族群外形完全相同：放得再遠（例如放錯樓層）也是同一片，算 1 個位置錯誤
                    bool sameShape = ShapedPair(missing, extra, stdById, stuById) &&
                                     SameShape(stdById[missing.StdElementId], stuById[extra.StuElementId]);

                    // 放錯樓層：同類型、水平位置幾乎一樣（30cm 內），只是高度差了一兩層 → 算 1 個位置（標高）錯誤
                    bool stacked = sameType && Math.Sqrt(Math.Pow(extra.X - missing.X, 2) + Math.Pow(extra.Y - missing.Y, 2)) <= 300.0 &&
                                   Math.Abs(extra.Z - missing.Z) <= 7000.0;

                    if (!(dist < radius || sameLine || sameShape || stacked)) continue;

                    // 方向不同的排在後面（同一面牆上一扇往左開、一扇往右開，各自配給方向相同的）
                    bool turned = ms != null && !ms.IsLinear && stuById.TryGetValue(extra.StuElementId, out var es) &&
                                  AngleDiff(ms.Rotation, es.Rotation) > 5.0;
                    double cost = dist + (sameType ? 0 : sameFamily ? 2000.0 : 3000.0) + (turned ? 1000.0 : 0);
                    candidates.Add((missing, extra, dist, cost));
                }
            }

            foreach (var cand in candidates.OrderBy(x => x.Cost))
            {
                var missing = cand.Missing;
                var extra = cand.Extra;
                if (removed.Contains(missing) || removed.Contains(extra)) continue;
                removed.Add(missing);
                removed.Add(extra);
                toRemove.Add(missing);
                toRemove.Add(extra);
                var shapeErr = ShapeChange(missing, extra, stdById, stuById);
                if (shapeErr != null)
                {
                    toAdd.Add(shapeErr);
                    continue;
                }
                // 類型也換了：算 1 個類型錯誤（說明裡附上位置差多少），不只說位置偏移
                var typeErr = TypeChange(missing, extra, cand.Dist, stdById, stuById);
                if (typeErr != null)
                {
                    toAdd.Add(typeErr);
                    continue;
                }
                toAdd.Add(new CompareError
                {
                    Type = ErrorType.WrongPosition,
                    Category = missing.Category,
                    X = missing.X,
                    Y = missing.Y,
                    Z = missing.Z,
                    StudentX = extra.X,
                    StudentY = extra.Y,
                    StudentZ = extra.Z,
                    Level = missing.Level,
                    StdElementId = missing.StdElementId,
                    StuElementId = extra.StuElementId,
                    RawStudentX = extra.RawStudentX,
                    RawStudentY = extra.RawStudentY,
                    RawStudentZ = extra.RawStudentZ,
                    HostId = missing.HostId,
                    CategoryKey = missing.CategoryKey,
                    FamilyName = missing.FamilyName,
                    FamilyType = missing.FamilyType,
                    Group = missing.Group,
                    Detail = PositionDetail(missing, extra) + RotationNote(missing, extra, stdById, stuById),
                    Magnitude = RotationNote(missing, extra, stdById, stuById).Length > 0 ? double.NaN : cand.Dist
                });
            }

            var correctedById = new Dictionary<long, ElementSnapshot>();
            foreach (var el in correctedStudent.Elements)
                if (!correctedById.ContainsKey(el.Id)) correctedById[el.Id] = el;
            PairDoorWindowSwaps(missingErrors, extraErrors, removed, toRemove, toAdd, stdById, stuById);
            PairSplitOpenings(errors, missingErrors, extraErrors, removed, toRemove, toAdd, filteredStd.Elements, stuById);
            PairFloorPieces(missingErrors, extraErrors, removed, toRemove, toAdd, stdById, correctedById);
            PairWallPieces(errors, missingErrors, extraErrors, removed, toRemove, toAdd, filteredStd.Elements, correctedStudent.Elements, stuById, Notices);

            foreach (var r in toRemove) errors.Remove(r);
            errors.AddRange(toAdd);

            var merged = MergeHostedParts(errors);
            merged = MergeStairRailings(merged, ErrorType.Missing, stdById, filteredStd.Elements);
            merged = MergeStairRailings(merged, ErrorType.Extra, stuById, filteredStu.Elements);
            var result = MergeJoinedShapes(MergeTypeEdits(MergeColumnDrag(MergeGroupMoves(MergeDependents(merged)), stdById)), stdById);
            // 樓層高程錯誤排在最前面（選了單一樓層時只列那一層的）
            result = DropLevelSideEffects(result, levelErrors, standard.Levels);
            result.InsertRange(0, levelErrors.Where(e => floorSet == null || floorSet.Contains(e.Level)));
            return result;
        }

        // 同一座樓梯（樓梯本身還在）少掉的扶手：
        //   - 這座樓梯的扶手全部沒畫 → 1 個錯誤
        //   - 只少了一部分 → 連在一起的（外框相接、間距 30cm 內）算 1 個，不連續的分開算
        // 多畫的扶手也一樣：同一座樓梯、連在一起的多餘扶手算 1 個
        private static List<CompareError> MergeStairRailings(List<CompareError> errors, ErrorType type,
            Dictionary<long, ElementSnapshot> byId, List<ElementSnapshot> model)
        {
            Func<CompareError, long> idOf = e => type == ErrorType.Missing ? e.StdElementId : e.StuElementId;
            var rails = errors.Where(e => e.Type == type && KeyOf(e) == "OST_StairsRailing" && byId.ContainsKey(idOf(e))).ToList();
            if (rails.Count < 2) return errors;

            var stairs = model.Where(e => KeyOf(e) == "OST_Stairs").ToList();
            long StairOf(ElementSnapshot r)
            {
                if (r.HostId != 0 && byId.TryGetValue(r.HostId, out var h) && KeyOf(h) == "OST_Stairs") return h.Id;
                var near = stairs.OrderBy(s => D(s, r)).FirstOrDefault(s => D(s, r) < 3000.0);
                return near?.Id ?? 0;
            }

            var result = new List<CompareError>(errors);
            foreach (var g in rails.GroupBy(e => StairOf(byId[idOf(e)])).Where(g => g.Key != 0 && g.Count() > 1))
            {
                var members = g.ToList();
                int stairRailCount = model.Count(e => KeyOf(e) == "OST_StairsRailing" && StairOf(e) == g.Key);
                bool allMissing = type == ErrorType.Missing && members.Count >= stairRailCount;

                // 分組：全部沒畫就一組；否則依外框是否相接分成幾段連續的
                var parent = Enumerable.Range(0, members.Count).ToArray();
                int Root(int a) { while (parent[a] != a) a = parent[a] = parent[parent[a]]; return a; }
                for (int i = 0; i < members.Count; i++)
                    for (int j = i + 1; j < members.Count; j++)
                        if (allMissing || BoxesTouch(byId[idOf(members[i])], byId[idOf(members[j])], 300.0))
                            parent[Root(i)] = Root(j);

                foreach (var comp in Enumerable.Range(0, members.Count).GroupBy(Root).Where(c => c.Count() > 1))
                {
                    var list = comp.Select(i => members[i]).ToList();
                    var leader = list[0];
                    leader.Related.AddRange(list.Skip(1));
                    foreach (var e in list.Skip(1)) result.Remove(e);
                    string what = type == ErrorType.Missing ? "\u5c11\u4e86" : "\u591a\u756b\u4e86";
                    leader.Detail += allMissing
                        ? $"\uff08\u9019\u5ea7\u6a13\u68af\u7684\u6276\u624b\u5168\u90e8\u6c92\u756b\uff0c\u5171 {list.Count} \u652f\uff0c\u7b97 1 \u500b\u932f\u8aa4\uff09"
                        : $"\uff08\u540c\u4e00\u5ea7\u6a13\u68af\u9023\u7e8c{what} {list.Count} \u652f\u6276\u624b\uff0c\u7b97 1 \u500b\u932f\u8aa4\uff09";
                }
            }
            return result;
        }

        private static double D(ElementSnapshot a, ElementSnapshot b) =>
            Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2) + Math.Pow(a.Z - b.Z, 2));

        // 兩個外框是否相接（間距 gap 以內）。舊的快照沒有外框資料：視為相接（整座樓梯算一組）
        private static bool BoxesTouch(ElementSnapshot a, ElementSnapshot b, double gap)
        {
            bool HasBox(ElementSnapshot e) => e.BoxMaxX > e.BoxMinX || e.BoxMaxY > e.BoxMinY;
            if (!HasBox(a) || !HasBox(b)) return true;
            return a.BoxMinX <= b.BoxMaxX + gap && b.BoxMinX <= a.BoxMaxX + gap &&
                   a.BoxMinY <= b.BoxMaxY + gap && b.BoxMinY <= a.BoxMaxY + gap &&
                   a.BoxMinZ <= b.BoxMaxZ + gap && b.BoxMinZ <= a.BoxMaxZ + gap;
        }

        // 主體錯了（例如樓梯改了寬度、轉了方向），依附在上面的構件（樓梯扶手）會跟著重新生成而移動：
        // 這是主體錯誤的結果，不另外算。只合併「位置偏移 / 旋轉錯誤」；
        // 扶手本身缺少、或扶手高度錯，仍然是學生另外做錯的事，照常各自計算
        private static List<CompareError> MergeDependents(List<CompareError> errors)
        {
            var byStdId = new Dictionary<long, CompareError>();
            foreach (var e in errors)
                if (e.StdElementId != 0 && !byStdId.ContainsKey(e.StdElementId)) byStdId[e.StdElementId] = e;
            var stairs = errors.Where(e => KeyOf(e) == "OST_Stairs").ToList();

            var result = new List<CompareError>(errors);
            var added = new Dictionary<CompareError, List<CompareError>>();
            foreach (var e in errors.Where(x => x.Type == ErrorType.WrongPosition || x.Type == ErrorType.WrongRotation))
            {
                CompareError parent = null;
                if (e.HostId != 0 && byStdId.TryGetValue(e.HostId, out var p) && p != e)
                    parent = p;
                else if (e.HostId == 0 && KeyOf(e) == "OST_StairsRailing")
                    parent = stairs.OrderBy(s => Dist(s, e)).FirstOrDefault(s => Dist(s, e) < 3000.0);
                if (parent == null || !result.Contains(parent)) continue;

                if (!added.TryGetValue(parent, out var list)) { list = new List<CompareError>(); added[parent] = list; }
                list.Add(e);
                parent.Related.Add(e);
                result.Remove(e);
            }
            foreach (var kv in added)
                kv.Key.Detail += $"\uff08\u4f9d\u9644\u5728\u4e0a\u9762\u7684 {kv.Value.Count} \u500b\u69cb\u4ef6\u8ddf\u8457\u6539\u8b8a\uff1a" +
                                 string.Join("\u3001", kv.Value.Select(r => $"{r.Category} {r.FamilyType}")) + "\uff09";
            return result;
        }


        // 線型構件沿自身方向的偏移，最多容許這麼多（且不超過構件長度的 40%）
        private const double ALONG_TOLERANCE = 1000.0;

        // 線型構件的水平方向（單位向量）與水平長度；沒有端點資料（舊快照）或是垂直的構件回傳 false
        private static bool TryAxis(ElementSnapshot e, out double ux, out double uy, out double len)
        {
            ux = uy = len = 0;
            if (!e.IsLinear) return false;
            double dx = e.EndX - e.StartX, dy = e.EndY - e.StartY;
            len = Math.Sqrt(dx * dx + dy * dy);
            if (len < 1.0) return false;
            ux = dx / len; uy = dy / len;
            return true;
        }

        // 刪掉一片內建族群（例如造型牆）時，原本和它接合的另一片少了被切掉的部分，外形跟著變大或變小：
        // 這是刪除造成的結果，不另外算。標準模型中外框相接（100mm 內）的內建族群「外形不同」，併進那個「缺少」錯誤
        private static List<CompareError> MergeJoinedShapes(List<CompareError> errors, Dictionary<long, ElementSnapshot> stdById)
        {
            var missing = errors.Where(e => e.Type == ErrorType.Missing &&
                                            stdById.TryGetValue(e.StdElementId, out var m) && HasShape(m)).ToList();
            if (missing.Count == 0) return errors;

            var result = new List<CompareError>(errors);
            var joined = new Dictionary<CompareError, List<CompareError>>();
            foreach (var e in errors.Where(x => x.Type == ErrorType.WrongAttr && x.DiffKeys.Count > 0 &&
                                                x.DiffKeys.All(ShapeKeys.IsShapeKey)))
            {
                if (!stdById.TryGetValue(e.StdElementId, out var s) || !HasShape(s)) continue;
                var parent = missing.FirstOrDefault(m => ShapeBoxesTouch(stdById[m.StdElementId], s, 100.0));
                if (parent == null) continue;
                if (!joined.TryGetValue(parent, out var list)) { list = new List<CompareError>(); joined[parent] = list; }
                list.Add(e);
                parent.Related.Add(e);
                result.Remove(e);
            }
            foreach (var kv in joined)
                kv.Key.Detail += $"\uff08\u65c1\u908a\u548c\u5b83\u63a5\u5408\u7684 {kv.Value.Count} \u500b\u69cb\u4ef6\u56e0\u6b64\u5916\u5f62\u6539\u8b8a\uff0c\u4e0d\u53e6\u5916\u7b97\uff1a" +
                                 string.Join("\u3001", kv.Value.Select(r => $"{r.Category} {r.FamilyType}")) + "\uff09";
            return result;
        }

        // 兩個內建族群的外框（中心 ± 長寬高的一半）是否相接（間距 gap 以內）
        private static bool ShapeBoxesTouch(ElementSnapshot a, ElementSnapshot b, double gap)
        {
            double N(ElementSnapshot e, string k) => e.Nums.TryGetValue(k, out var v) ? v : 0;
            return Math.Abs(a.X - b.X) <= (N(a, ShapeKeys.Length) + N(b, ShapeKeys.Length)) / 2 + gap &&
                   Math.Abs(a.Y - b.Y) <= (N(a, ShapeKeys.Width) + N(b, ShapeKeys.Width)) / 2 + gap &&
                   Math.Abs(a.Z - b.Z) <= (N(a, ShapeKeys.Height) + N(b, ShapeKeys.Height)) / 2 + gap;
        }

        private static bool IsColumnKey(string key) => key == "OST_StructuralColumns" || key == "\u7d50\u69cb\u67f1";
        private static bool IsBeamKey(string key) => key == "OST_StructuralFraming" || key == "\u7d50\u69cb\u69cb\u67b6";

        // 柱錯了（移位、尺寸錯），接在這根柱上的梁會跟著被拉動或縮短：算在柱的錯誤裡，不另外算。
        // 判斷「接在柱上」：標準模型中梁的任一端點，水平距離柱中心 1m 內、高度在柱的範圍附近
        private static List<CompareError> MergeColumnDrag(List<CompareError> errors, Dictionary<long, ElementSnapshot> stdById)
        {
            // 只算「柱本身動了」的錯（偏移、旋轉、尺寸）：多出來的柱（例如原地重複一根）不會拉動梁，梁自己的錯照算
            var cols = errors.Where(e => IsColumnKey(KeyOf(e)) &&
                (e.Type == ErrorType.WrongPosition || e.Type == ErrorType.WrongRotation || e.Type == ErrorType.WrongAttr)).ToList();
            if (cols.Count == 0) return errors;

            var result = new List<CompareError>(errors);
            var dragged = new Dictionary<CompareError, List<CompareError>>();
            foreach (var b in errors.Where(e => IsBeamKey(KeyOf(e)) &&
                                                (e.Type == ErrorType.WrongPosition || e.Type == ErrorType.WrongRotation)))
            {
                if (!stdById.TryGetValue(b.StdElementId, out var beam) || !TryAxis(beam, out _, out _, out _)) continue;
                var col = cols.FirstOrDefault(c => EndNear(beam, c));
                if (col == null) continue;
                if (!dragged.TryGetValue(col, out var list)) { list = new List<CompareError>(); dragged[col] = list; }
                list.Add(b);
                col.Related.Add(b);
                result.Remove(b);
            }
            foreach (var kv in dragged)
            {
                var beams = kv.Value.Select(b => b.FamilyType).Distinct();
                kv.Key.Detail += $"\uff08\u9023\u5e36\u5f71\u97ff\u63a5\u5728\u9019\u6839\u67f1\u4e0a\u7684 {kv.Value.Count} \u6839\u6881\uff1a{string.Join("、", beams)}\uff09";
            }
            return result;
        }

        private static bool EndNear(ElementSnapshot beam, CompareError col)
        {
            bool Near(double x, double y, double z) =>
                Math.Sqrt(Math.Pow(x - col.X, 2) + Math.Pow(y - col.Y, 2)) < 1000.0 && Math.Abs(z - col.Z) < 4000.0;
            return Near(beam.StartX, beam.StartY, beam.StartZ) || Near(beam.EndX, beam.EndY, beam.EndZ);
        }


        // 屬於「類型」的參數：改的是類型內容，所有用這個類型的構件會一起改變
        private static readonly HashSet<string> TypeLevelKeys = new HashSet<string>
        {
            "\u6700\u5927\u7d1a\u9ad8", "\u6700\u5c0f\u7d1a\u6df1", "\u5e73\u53f0\u539a\u5ea6", "\u6276\u624b\u9ad8\u5ea6", "\u539a\u5ea6"
        };

        // 直接修改了類型內容（例如把「900mm 方管」的扶手高度改成 700），使用這個類型的每個構件都會不同。
        // 學生只做錯一件事，所以類型、差異內容都相同的屬性錯誤合併成 1 個
        private static List<CompareError> MergeTypeEdits(List<CompareError> errors)
        {
            var result = new List<CompareError>(errors);
            var groups = errors
                .Where(e => e.Type == ErrorType.WrongAttr && e.DiffKeys != null && e.DiffKeys.Count > 0 &&
                            e.DiffKeys.All(key => TypeLevelKeys.Contains(key)))
                .GroupBy(e => $"{KeyOf(e)}|{e.FamilyName}|{e.FamilyType}|{e.Detail}")
                .Where(g => g.Count() > 1);
            foreach (var g in groups)
            {
                var members = g.ToList();
                var leader = members[0];
                leader.Related.AddRange(members.Skip(1));
                leader.Detail += $"\uff08\u76f4\u63a5\u4fee\u6539\u4e86\u985e\u578b\u300c{leader.FamilyType}\u300d\u7684\u5167\u5bb9\uff0c\u4f7f\u7528\u6b64\u985e\u578b\u7684 {members.Count} \u500b\u69cb\u4ef6\u90fd\u53d7\u5f71\u97ff\uff0c\u7b97 1 \u500b\u932f\u8aa4\uff09";
                foreach (var e in members.Skip(1)) result.Remove(e);
            }
            return result;
        }


        // 整個構件缺少（或多餘）時，依附在它上面、也一起缺少的構件不另外算錯：
        // 少一座樓梯＝1 個錯誤（不是樓梯＋扶手各一個）；少一面牆＝1 個錯誤（牆上的門窗不另算）。
        // 樓梯還在、只是級深或平台錯，仍然照常各自報錯
        private static List<CompareError> MergeHostedParts(List<CompareError> errors)
        {
            var result = new List<CompareError>(errors);
            foreach (var type in new[] { ErrorType.Missing, ErrorType.Extra })
            {
                var list = errors.Where(e => e.Type == type).ToList();
                Func<CompareError, long> idOf = e => type == ErrorType.Missing ? e.StdElementId : e.StuElementId;
                var byId = new Dictionary<long, CompareError>();
                foreach (var e in list)
                    if (idOf(e) != 0 && !byId.ContainsKey(idOf(e))) byId[idOf(e)] = e;
                var stairs = list.Where(e => KeyOf(e) == "OST_Stairs").ToList();

                foreach (var e in list)
                {
                    CompareError parent = null;
                    if (e.HostId != 0 && byId.TryGetValue(e.HostId, out var p) && p != e)
                        parent = p;
                    else if (e.HostId == 0 && KeyOf(e) == "OST_StairsRailing")
                    {
                        // 有些模型的樓梯扶手沒有記錄依附的樓梯：用位置判斷（3m 內最近的那座）
                        parent = stairs.OrderBy(s => Dist(s, e)).FirstOrDefault(s => Dist(s, e) < 3000.0);
                    }
                    if (parent == null) continue;
                    parent.Related.Add(e);
                    result.Remove(e);
                }

                foreach (var parent in list.Where(e => result.Contains(e) && e.Related.Count > 0))
                {
                    parent.Detail += $"\uff08\u9023\u540c\u4f9d\u9644\u7684 {parent.Related.Count} \u500b\u69cb\u4ef6\uff1a" +
                                     string.Join("\u3001", parent.Related.Select(r => $"{r.Category} {r.FamilyType}")) + "\uff09";
                }
            }
            return result;
        }

        private static double Dist(CompareError a, CompareError b) =>
            Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2) + Math.Pow(a.Z - b.Z, 2));

        // 一起被移動的構件算一個錯誤：位移量相同（差 20mm 內，或位移量的 15% 內）、彼此相鄰（5m 內，可串連）的「位置偏移」合併。
        //   例：隔間牆移了 1055mm，旁邊兩扇門跟著移了 965、1145mm（局部整體偏移）→ 1 個錯誤
        // 例如一面牆移走時，鎖在一起的另一面牆和牆上的門也跟著移動——學生只做錯了一件事
        private static List<CompareError> MergeGroupMoves(List<CompareError> errors)
        {
            var moves = errors.Where(e => e.Type == ErrorType.WrongPosition).ToList();
            if (moves.Count < 2) return errors;

            int n = moves.Count;
            var parent = Enumerable.Range(0, n).ToArray();
            int Root(int a) { while (parent[a] != a) a = parent[a] = parent[parent[a]]; return a; }

            for (int i = 0; i < n; i++)
            {
                for (int j = i + 1; j < n; j++)
                {
                    var a = moves[i]; var b = moves[j];
                    double ddx = (a.StudentX - a.X) - (b.StudentX - b.X);
                    double ddy = (a.StudentY - a.Y) - (b.StudentY - b.Y);
                    double ddz = (a.StudentZ - a.Z) - (b.StudentZ - b.Z);
                    double la = Math.Sqrt(Math.Pow(a.StudentX - a.X, 2) + Math.Pow(a.StudentY - a.Y, 2) + Math.Pow(a.StudentZ - a.Z, 2));
                    double lb = Math.Sqrt(Math.Pow(b.StudentX - b.X, 2) + Math.Pow(b.StudentY - b.Y, 2) + Math.Pow(b.StudentZ - b.Z, 2));
                    if (Math.Sqrt(ddx * ddx + ddy * ddy + ddz * ddz) > Math.Max(20.0, 0.15 * Math.Max(la, lb))) continue;
                    double dist = Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2) + Math.Pow(a.Z - b.Z, 2));
                    if (dist > 5000.0) continue;
                    parent[Root(i)] = Root(j);
                }
            }

            var result = new List<CompareError>(errors);
            foreach (var grp in Enumerable.Range(0, n).GroupBy(Root).Where(g => g.Count() > 1))
            {
                // 代表的構件：結構 → 牆 → 樓板 → 其他（門窗等跟著移動的放後面）
                var members = grp.Select(i => moves[i]).OrderBy(e => MoveRank(KeyOf(e))).ToList();
                var leader = members[0];
                leader.Related = members.Skip(1).ToList();
                leader.Detail += $"\uff08\u540c\u4e00\u7d44\u4e00\u8d77\u504f\u79fb\u7684\u9084\u6709 {leader.Related.Count} \u500b\u69cb\u4ef6\uff1a" +
                                 string.Join("\u3001", leader.Related.Select(e => $"{e.Category} {e.FamilyType}")) + "\uff09";
                foreach (var e in leader.Related) result.Remove(e);
            }
            return result;
        }

        private static int MoveRank(string key)
        {
            switch (key ?? "")
            {
                case "OST_StructuralColumns": case "\u7d50\u69cb\u67f1": return 0;
                case "OST_StructuralFraming": case "\u7d50\u69cb\u69cb\u67b6": return 1;
                case "OST_Walls": case "\u7246": return 2;
                case "OST_Floors": case "\u6a13\u677f": return 3;
                default: return 4;
            }
        }

        // 錯誤帶上構件的類別代碼、族群、類型、分組
        private static CompareError Info(CompareError err, ElementSnapshot el)
        {
            err.CategoryKey = el.CategoryKey;
            err.FamilyName = el.FamilyName;
            err.FamilyType = el.FamilyType;
            err.Group = GroupOf(KeyOf(el));
            err.HostId = el.HostId;
            return err;
        }

        // 位置偏移的說明。水平位置一樣、只有高度不同時說「標高不同」（例如梁或窗台放錯高度、柱頂設錯），
        // 不然說水平位置，高度也差超過 100mm 時再補一句高度
        public const double HeightOnlyHorizontalTol = 10.0;   // 水平差在 10mm 內，視為只有高度不同
        private const double LEGACY_PAIR_RADIUS = 1500.0;

        private static bool IsDoorOrWindow(string key) => key == "OST_Doors" || key == "OST_Windows";

        private static double WidthOf(ElementSnapshot e) =>
            e != null && e.Nums != null && e.Nums.TryGetValue(WIDTH_KEY, out double w) ? w : 0;

        private static CompareError PairError(CompareError missing, CompareError extra, List<string> keys, string detail) =>
            new CompareError
            {
                Type = ErrorType.WrongAttr,
                Category = missing.Category,
                X = missing.X,
                Y = missing.Y,
                Z = missing.Z,
                StudentX = extra.X,
                StudentY = extra.Y,
                StudentZ = extra.Z,
                Level = missing.Level,
                StdElementId = missing.StdElementId,
                StuElementId = extra.StuElementId,
                RawStudentX = extra.RawStudentX,
                RawStudentY = extra.RawStudentY,
                RawStudentZ = extra.RawStudentZ,
                HostId = missing.HostId,
                CategoryKey = missing.CategoryKey,
                FamilyName = missing.FamilyName,
                FamilyType = missing.FamilyType,
                Group = missing.Group,
                DiffKeys = keys,
                Detail = detail
            };

        // 門、窗放錯種類：標準是門（例如落地門窗），學生在同一個位置（同一層、水平 60cm 內）放了窗，或反過來
        // → 算 1 個類型錯誤，不算缺少＋多餘
        private static void PairDoorWindowSwaps(List<CompareError> missingErrors, List<CompareError> extraErrors,
            HashSet<CompareError> removed, List<CompareError> toRemove, List<CompareError> toAdd,
            Dictionary<long, ElementSnapshot> stdById, Dictionary<long, ElementSnapshot> stuById)
        {
            foreach (var missing in missingErrors)
            {
                if (removed.Contains(missing) || !IsDoorOrWindow(KeyOf(missing))) continue;
                CompareError best = null;
                double bestD = 600.0;
                foreach (var extra in extraErrors)
                {
                    if (removed.Contains(extra) || !IsDoorOrWindow(KeyOf(extra)) || KeyOf(extra) == KeyOf(missing)) continue;
                    if (!string.IsNullOrEmpty(missing.Level) && !string.IsNullOrEmpty(extra.Level) && missing.Level != extra.Level) continue;
                    double d = Math.Sqrt(Math.Pow(extra.X - missing.X, 2) + Math.Pow(extra.Y - missing.Y, 2));
                    if (d <= bestD) { best = extra; bestD = d; }
                }
                if (best == null || !stdById.TryGetValue(missing.StdElementId, out var s) ||
                    !stuById.TryGetValue(best.StuElementId, out var t))
                    continue;
                removed.Add(missing);
                removed.Add(best);
                toRemove.Add(missing);
                toRemove.Add(best);
                toAdd.Add(PairError(missing, best, new List<string> { TYPE_KEY },
                    $"\u3010{missing.Category}\u3011\u9019\u88e1\u61c9\u8a72\u662f\u300c{Describe(s)}\u300d\uff0c\u5b78\u751f\u653e\u7684\u662f\u3010{best.Category}\u3011\u300c{Describe(t)}\u300d\uff08\u9580\u3001\u7a97\u7a2e\u985e\u4e0d\u540c\uff0c\u7b97 1 \u500b\u985e\u578b\u932f\u8aa4\uff09"));
            }
        }

        // 門窗畫法不同：多出來的門窗緊貼在一個有畫到的標準門窗旁邊（兩個寬度範圍相接），
        // 通常是把一個組合窗（例如角窗）拆成兩個畫 → 算那個門窗畫錯（屬性錯誤），不算多餘
        private static void PairSplitOpenings(List<CompareError> errors, List<CompareError> missingErrors, List<CompareError> extraErrors,
            HashSet<CompareError> removed, List<CompareError> toRemove, List<CompareError> toAdd,
            List<ElementSnapshot> stdElements, Dictionary<long, ElementSnapshot> stuById)
        {
            // 學生有畫到的標準門窗（位置對或放錯位置都算），標準這個也沒畫的話照原本的缺少／多餘
            var stillMissing = new HashSet<long>(missingErrors.Where(m => !removed.Contains(m)).Select(m => m.StdElementId));
            foreach (var extra in extraErrors)
            {
                if (removed.Contains(extra) || !IsDoorOrWindow(KeyOf(extra))) continue;
                if (!stuById.TryGetValue(extra.StuElementId, out var t)) continue;
                ElementSnapshot best = null;
                double bestD = double.MaxValue;
                foreach (var s in stdElements)
                {
                    if (KeyOf(s) != KeyOf(extra) || stillMissing.Contains(s.Id)) continue;
                    if (!string.IsNullOrEmpty(s.Level) && !string.IsNullOrEmpty(extra.Level) && s.Level != extra.Level) continue;
                    if (Math.Abs(s.Z - extra.Z) > 1500.0) continue;
                    double d = Math.Sqrt(Math.Pow(s.X - extra.X, 2) + Math.Pow(s.Y - extra.Y, 2));
                    double reach = WidthOf(s) / 2 + WidthOf(t) / 2 + 200.0;
                    if (WidthOf(s) > 0 && WidthOf(t) > 0 && d <= reach && d < bestD) { best = s; bestD = d; }
                }
                if (best == null) continue;
                removed.Add(extra);
                toRemove.Add(extra);
                // 這個標準門窗本身已經有錯（例如拆成兩個畫，另一半放錯位置、尺寸不同）：併成同一個錯誤，不重複記
                var own = errors.Concat(toAdd).FirstOrDefault(e => e.StdElementId == best.Id && !toRemove.Contains(e) &&
                                                                  e.Type != ErrorType.Missing && e.Type != ErrorType.Extra);
                if (own != null)
                {
                    string ownDetail = Regex.Replace(own.Detail ?? "", @"^\u3010[^\u3011]*\u3011", "");
                    own.Type = ErrorType.WrongAttr;
                    own.Magnitude = double.NaN;
                    if (own.DiffKeys == null) own.DiffKeys = new List<string>();
                    if (!own.DiffKeys.Contains(DRAW_KEY)) own.DiffKeys.Insert(0, DRAW_KEY);
                    own.Detail = $"\u3010{best.Category}\u3011\u756b\u6cd5\u548c\u6a19\u6e96\u4e0d\u540c\uff1a\u6a19\u6e96\u6a21\u578b\u9019\u88e1\u662f\u4e00\u500b\u300c{Describe(best)}\u300d\uff0c\u5b78\u751f\u62c6\u6210\u5169\u500b\u756b\uff08\u65c1\u908a\u591a\u4e86\u4e00\u500b\u300c{Describe(t)}\u300d\uff09\uff1b" + ownDetail;
                    own.Related.Add(extra);
                    continue;
                }
                var err = PairError(new CompareError
                {
                    Category = best.Category, X = best.X, Y = best.Y, Z = best.Z, Level = best.Level,
                    StdElementId = best.Id, HostId = best.HostId, CategoryKey = best.CategoryKey,
                    FamilyName = best.FamilyName, FamilyType = best.FamilyType, Group = extra.Group
                }, extra, new List<string> { DRAW_KEY },
                    $"\u3010{best.Category}\u3011\u756b\u6cd5\u548c\u6a19\u6e96\u4e0d\u540c\uff1a\u6a19\u6e96\u6a21\u578b\u9019\u88e1\u662f\u4e00\u500b\u300c{Describe(best)}\u300d\uff0c\u5b78\u751f\u5728\u65c1\u908a\u591a\u756b\u4e86\u4e00\u500b\u300c{Describe(t)}\u300d\uff08\u53ef\u80fd\u662f\u628a\u4e00\u500b\u69cb\u4ef6\u62c6\u6210\u5169\u500b\u756b\uff0c\u6216\u756b\u932f\uff09");
                toAdd.Add(err);
            }
        }

        // 配對到的缺少＋多餘族群或類型不同（比對屬性時有「族群」「類型」差異；牆、門窗等只看尺寸的照舊算位置偏移）
        private CompareError TypeChange(CompareError missing, CompareError extra, double dist,
            Dictionary<long, ElementSnapshot> stdById, Dictionary<long, ElementSnapshot> stuById)
        {
            if (!stdById.TryGetValue(missing.StdElementId, out var s) || !stuById.TryGetValue(extra.StuElementId, out var t)) return null;
            if (SameFamilyName(s.FamilyName, t.FamilyName) && SameTypeName(s.FamilyType, t.FamilyType, AnyOrderDims(s))) return null;
            var msgs = CheckAttributes(s, t, out var keys);
            if (!keys.Contains(TYPE_KEY) && !keys.Contains(FAMILY_KEY)) return null;
            return PairError(missing, extra, keys,
                string.Join("\uff1b", msgs) + $"\uff1b\u4f4d\u7f6e\u4e5f\u5dee\u4e86 {dist:F0} mm");
        }

        // 配成位置偏移的兩個構件方向也不同（例如馬桶繞插入點轉了 180 度，中心跟著移動）：說明裡補一句，不另算錯誤
        private static string RotationNote(CompareError missing, CompareError extra,
            Dictionary<long, ElementSnapshot> stdById, Dictionary<long, ElementSnapshot> stuById)
        {
            if (!stdById.TryGetValue(missing.StdElementId, out var s) || !stuById.TryGetValue(extra.StuElementId, out var t)) return "";
            if (s.IsLinear || t.IsLinear || !OrientationDiffers(s, t, out _)) return "";
            return $"\uff1b\u65b9\u5411\u4e5f\u4e0d\u540c\uff1a\u65cb\u8f49\u89d2\u5ea6\u61c9\u70ba {s.Rotation:F1}\u00b0\uff0c\u5b78\u751f\u7684\u662f {t.Rotation:F1}\u00b0";
        }

        // 原地重複放的構件（和另一個同類型的學生構件位置完全一樣）就是「重複」，不拿去配附近缺少的構件
        // （例如上一層的樓梯被刪、下一層的樓梯又原地多放一座，不是「樓梯放錯樓層」）。
        // 同一處好幾個都是多餘的（整組搬走又重複），留一個可以配
        private static HashSet<CompareError> DuplicateExtras(List<CompareError> extraErrors, List<ElementSnapshot> stuElements,
            Dictionary<long, ElementSnapshot> stuById)
        {
            var result = new HashSet<CompareError>();
            if (extraErrors.Count == 0) return result;
            var extraIds = new HashSet<long>(extraErrors.Select(e => e.StuElementId));
            var groups = new Dictionary<string, List<ElementSnapshot>>();
            foreach (var el in stuElements)
            {
                string k = el.CategoryKey + "|" + el.FamilyName + "|" + el.FamilyType;
                if (!groups.TryGetValue(k, out var list)) groups[k] = list = new List<ElementSnapshot>();
                list.Add(el);
            }
            foreach (var ex in extraErrors)
            {
                if (!stuById.TryGetValue(ex.StuElementId, out var el)) continue;
                if (!groups.TryGetValue(el.CategoryKey + "|" + el.FamilyName + "|" + el.FamilyType, out var same)) continue;
                foreach (var o in same)
                    if (o.Id != el.Id && (!extraIds.Contains(o.Id) || o.Id < el.Id) && SamePlace(el, o)) { result.Add(ex); break; }
            }
            return result;
        }

        private static bool SamePlace(ElementSnapshot a, ElementSnapshot b)
        {
            const double tol = 50.0;
            if (Math.Abs(a.X - b.X) > tol || Math.Abs(a.Y - b.Y) > tol || Math.Abs(a.Z - b.Z) > tol) return false;
            if (!a.IsLinear || !b.IsLinear) return a.IsLinear == b.IsLinear;
            bool Near(double x1, double y1, double x2, double y2) => Math.Abs(x1 - x2) <= tol && Math.Abs(y1 - y2) <= tol;
            return (Near(a.StartX, a.StartY, b.StartX, b.StartY) && Near(a.EndX, a.EndY, b.EndX, b.EndY)) ||
                   (Near(a.StartX, a.StartY, b.EndX, b.EndY) && Near(a.EndX, a.EndY, b.StartX, b.StartY));
        }

        // 樓層高程錯連帶的牆高差：牆的頂部或底部接在移動過的樓層上，牆高剛好差這一層移動的量
        // （頂部約束有偏移時，前面依樓層換算可能沒換到）→ 是樓層造成的，不另外算，記在那一層的樓層錯誤說明裡
        private static List<CompareError> DropLevelSideEffects(List<CompareError> errors, List<CompareError> levelErrors,
            List<LevelSnapshot> levels)
        {
            if (levelErrors == null || levelErrors.Count == 0 || levels == null || levels.Count == 0) return errors;
            var delta = new Dictionary<string, double>();
            foreach (var le in levelErrors)
                if (!string.IsNullOrEmpty(le.Level)) delta[le.Level] = le.StudentZ - le.Z;
            var order = levels.OrderBy(l => l.Elevation).Select(l => l.Name).ToList();
            string Above(string lv) { int i = order.IndexOf(lv); return i >= 0 && i + 1 < order.Count ? order[i + 1] : null; }

            var result = new List<CompareError>(errors);
            var counts = new Dictionary<string, int>();
            foreach (var e in errors)
            {
                if (e.Type != ErrorType.WrongAttr || e.DiffKeys == null || e.DiffKeys.Count == 0 ||
                    !e.DiffKeys.All(k => k == WALL_HEIGHT_KEY) || double.IsNaN(e.Magnitude)) continue;
                string cause = null;
                foreach (var lv in new[] { e.Level, Above(e.Level) })
                    if (lv != null && delta.TryGetValue(lv, out double d) && Math.Abs(Math.Abs(d) - e.Magnitude) <= 1.0) { cause = lv; break; }
                if (cause == null) continue;
                result.Remove(e);
                counts[cause] = (counts.TryGetValue(cause, out int n) ? n : 0) + 1;
            }
            foreach (var le in levelErrors)
                if (le.Level != null && counts.TryGetValue(le.Level, out int n))
                    le.Detail += $"\uff1b\u53e6\u5916 {n} \u9762\u7246\u63a5\u5728\u9019\u4e00\u5c64\uff0c\u7246\u9ad8\u8ddf\u8457\u6539\u8b8a\uff0c\u4e5f\u4e0d\u53e6\u5916\u7b97";
            return result;
        }

        private static bool HasBoxXY(ElementSnapshot e) => e != null && e.BoxMaxX > e.BoxMinX && e.BoxMaxY > e.BoxMinY;

        private static double AreaXY(ElementSnapshot e) => (e.BoxMaxX - e.BoxMinX) * (e.BoxMaxY - e.BoxMinY);

        private static double OverlapXY(ElementSnapshot a, ElementSnapshot b) =>
            Math.Max(0, Math.Min(a.BoxMaxX, b.BoxMaxX) - Math.Max(a.BoxMinX, b.BoxMinX)) *
            Math.Max(0, Math.Min(a.BoxMaxY, b.BoxMaxY) - Math.Max(a.BoxMinY, b.BoxMinY));

        private static bool PiecesOverlap(ElementSnapshot a, ElementSnapshot b) =>
            HasBoxXY(a) && HasBoxXY(b) && Math.Abs(a.Z - b.Z) <= 300.0 &&
            OverlapXY(a, b) >= 0.5 * Math.Min(AreaXY(a), AreaXY(b));

        private static string BoxText(ElementSnapshot e) => $"{e.BoxMaxX - e.BoxMinX:F0} x {e.BoxMaxY - e.BoxMinY:F0} mm";

        // 樓板切塊方式不同：標準和學生的樓板在同一個高度、外框大幅重疊，但分塊不同（例如標準 2 塊、學生畫成 1 塊），
        // 中心點差很遠、依距離配不起來 → 算那塊樓板畫錯（1 個屬性錯誤），不算缺少＋多餘。
        // 需要樓板的外框資料（新版快照才有；舊快照照原本的缺少＋多餘）
        private static void PairFloorPieces(List<CompareError> missingErrors, List<CompareError> extraErrors,
            HashSet<CompareError> removed, List<CompareError> toRemove, List<CompareError> toAdd,
            Dictionary<long, ElementSnapshot> stdById, Dictionary<long, ElementSnapshot> correctedById)
        {
            bool IsFloor(CompareError e) => KeyOf(e) == "OST_Floors";
            ElementSnapshot StdOf(CompareError e) => stdById.TryGetValue(e.StdElementId, out var s) ? s : null;
            ElementSnapshot StuOf(CompareError e) => correctedById.TryGetValue(e.StuElementId, out var s) ? s : null;

            // 重疊的缺少、多餘樓板連成一組（標準 2 塊對學生 1 塊、標準 1 塊對學生 2 塊…），每一組算 1 個錯誤
            var ms = missingErrors.Where(m => !removed.Contains(m) && IsFloor(m) && HasBoxXY(StdOf(m))).ToList();
            var xs = extraErrors.Where(x => !removed.Contains(x) && IsFloor(x) && HasBoxXY(StuOf(x))).ToList();
            if (ms.Count == 0 || xs.Count == 0) return;
            int n = ms.Count + xs.Count;
            var parent = Enumerable.Range(0, n).ToArray();
            int Root(int a) { while (parent[a] != a) a = parent[a] = parent[parent[a]]; return a; }
            for (int i = 0; i < ms.Count; i++)
                for (int j = 0; j < xs.Count; j++)
                    if (PiecesOverlap(StdOf(ms[i]), StuOf(xs[j])))
                        parent[Root(i)] = Root(ms.Count + j);

            foreach (var comp in Enumerable.Range(0, n).GroupBy(Root))
            {
                var cm = comp.Where(k => k < ms.Count).Select(k => ms[k]).OrderByDescending(m => AreaXY(StdOf(m))).ToList();
                var cx = comp.Where(k => k >= ms.Count).Select(k => xs[k - ms.Count]).OrderByDescending(x => AreaXY(StuOf(x))).ToList();
                if (cm.Count == 0 || cx.Count == 0) continue;
                foreach (var e in cm.Concat(cx)) { removed.Add(e); toRemove.Add(e); }
                var leader = cm[0];
                string detail = $"\u3010{leader.Category}\u3011\u756b\u6cd5\u548c\u6a19\u6e96\u4e0d\u540c\uff1a\u5916\u6846\uff08\u9577 x \u5bec\uff09\u61c9\u70ba {BoxText(StdOf(leader))}\uff0c\u5b78\u751f\u7684\u662f {BoxText(StuOf(cx[0]))}";
                if (cm.Count > 1 || cx.Count > 1)
                    detail += $"\uff1b\u9019\u500b\u7bc4\u570d\u6a19\u6e96\u6709 {cm.Count} \u584a\uff0c\u5b78\u751f\u756b\u6210 {cx.Count} \u584a";
                var err = PairError(leader, cx[0], new List<string> { DRAW_KEY }, detail);
                err.Related.AddRange(cm.Skip(1));
                err.Related.AddRange(cx.Skip(1));
                toAdd.Add(err);
            }
        }

        // 牆分段方式不同：標準在同一直線上分成好幾面（例如中間有柱），學生畫成一面長牆，或反過來。
        // 中心點差很遠、依距離配不起來 → 同一直線上重疊的缺少／多餘牆合成 1 個「畫法不同」，不算缺少＋多餘
        private static void PairWallPieces(List<CompareError> errors, List<CompareError> missingErrors, List<CompareError> extraErrors,
            HashSet<CompareError> removed, List<CompareError> toRemove, List<CompareError> toAdd,
            List<ElementSnapshot> stdElements, List<ElementSnapshot> stuElements, Dictionary<long, ElementSnapshot> stuById,
            List<string> notices)
        {
            bool IsWall(ElementSnapshot e) => e != null && KeyOf(e) == "OST_Walls" && TryAxis(e, out _, out _, out _);
            var stdWalls = stdElements.Where(IsWall).ToList();
            var stuWalls = stuElements.Where(IsWall).ToList();   // 學生的已校正整棟偏移
            if (stdWalls.Count == 0 || stuWalls.Count == 0) return;
            var stdIndex = new Dictionary<long, int>();
            for (int i = 0; i < stdWalls.Count; i++) if (!stdIndex.ContainsKey(stdWalls[i].Id)) stdIndex[stdWalls[i].Id] = i;
            var stuIndex = new Dictionary<long, int>();
            for (int j = 0; j < stuWalls.Count; j++) if (!stuIndex.ContainsKey(stuWalls[j].Id)) stuIndex[stuWalls[j].Id] = j;

            int ns = stdWalls.Count;
            var parent = Enumerable.Range(0, ns + stuWalls.Count).ToArray();
            int Root(int a) { while (parent[a] != a) a = parent[a] = parent[parent[a]]; return a; }
            int Best(ElementSnapshot w, List<ElementSnapshot> others)
            {
                int best = -1;
                double bestOv = 0;
                for (int k = 0; k < others.Count; k++)
                {
                    double ov = LineOverlap(w, others[k]);
                    if (ov > bestOv) { bestOv = ov; best = k; }
                }
                return best;
            }

            var usedStd = new HashSet<int>();
            var usedStu = new HashSet<int>();
            foreach (var m in missingErrors)
            {
                if (removed.Contains(m) || !stdIndex.TryGetValue(m.StdElementId, out int i)) continue;
                int j = Best(stdWalls[i], stuWalls);
                if (j < 0) continue;
                parent[Root(i)] = Root(ns + j);
                usedStd.Add(i);
                usedStu.Add(j);
            }
            foreach (var x in extraErrors)
            {
                if (removed.Contains(x) || !stuIndex.TryGetValue(x.StuElementId, out int j)) continue;
                int i = Best(stuWalls[j], stdWalls);
                if (i < 0) continue;
                parent[Root(i)] = Root(ns + j);
                usedStd.Add(i);
                usedStu.Add(j);
            }
            if (usedStd.Count == 0) return;
            // 同一段上其他重疊的牆也算進來（標準 2 面、學生 1 面時，有配到的那一面也要算）
            foreach (int j in usedStu.ToList())
                for (int i = 0; i < ns; i++)
                    if (LineOverlap(stuWalls[j], stdWalls[i]) > 0) { parent[Root(i)] = Root(ns + j); usedStd.Add(i); }
            foreach (int i in usedStd.ToList())
                for (int j = 0; j < stuWalls.Count; j++)
                    if (LineOverlap(stdWalls[i], stuWalls[j]) > 0) { parent[Root(i)] = Root(ns + j); usedStu.Add(j); }

            var sameSplit = new SortedDictionary<string, int>(StringComparer.Ordinal);   // 只是分段不同的段數（每層）
            foreach (var comp in usedStd.Concat(usedStu.Select(j => ns + j)).GroupBy(Root))
            {
                var sIdx = comp.Where(k => k < ns).ToList();
                var tIdx = comp.Where(k => k >= ns).Select(k => k - ns).ToList();
                if (sIdx.Count == 0 || tIdx.Count == 0) continue;
                var sIds = new HashSet<long>(sIdx.Select(i => stdWalls[i].Id));
                var tIds = new HashSet<long>(tIdx.Select(j => stuWalls[j].Id));
                var ms = missingErrors.Where(m => !removed.Contains(m) && sIds.Contains(m.StdElementId)).ToList();
                var xs = extraErrors.Where(x => !removed.Contains(x) && tIds.Contains(x.StuElementId)).ToList();
                if (ms.Count + xs.Count == 0) continue;
                foreach (var e in ms.Concat(xs)) { removed.Add(e); toRemove.Add(e); }

                double lenS = sIdx.Sum(i => Length(stdWalls[i])), lenT = tIdx.Sum(j => Length(stuWalls[j]));

                // 只是分段方式不同、牆畫的範圍一樣（例如在門口斷開、或一面長牆穿過柱子）：模型看起來一樣，只提醒、不算錯
                var s0a = stdWalls[sIdx[0]];
                double coverS = UnionOnAxis(s0a, sIdx.Select(i => stdWalls[i]));
                double coverT = UnionOnAxis(s0a, tIdx.Select(j => stuWalls[j]));
                double common = CommonOnAxis(s0a, sIdx.Select(i => stdWalls[i]), tIdx.Select(j => stuWalls[j]));
                if (coverS + coverT - 2 * common <= Math.Max(50.0, 0.05 * coverS))
                {
                    string lv = string.IsNullOrEmpty(s0a.Level) ? "?" : s0a.Level;
                    sameSplit[lv] = (sameSplit.TryGetValue(lv, out int n) ? n : 0) + 1;
                    continue;
                }

                string piece = $"\u9019\u4e00\u6bb5\u6a19\u6e96\u662f {sIdx.Count} \u9762\u7246\uff08\u5171 {lenS:F0} mm\uff09\uff0c\u5b78\u751f\u756b\u6210 {tIdx.Count} \u9762\uff08\u5171 {lenT:F0} mm\uff09";

                // 這一段裡的牆本身已經有錯（例如牆高不對）：併成同一個錯誤，不重複記
                var own = errors.Concat(toAdd).FirstOrDefault(e => !toRemove.Contains(e) && e.Type != ErrorType.Missing &&
                    e.Type != ErrorType.Extra && (sIds.Contains(e.StdElementId) || tIds.Contains(e.StuElementId)));
                if (own != null)
                {
                    // 原本的錯誤只是因為分段不同、兩面牆中心點不同而配成「位置偏移」：改說畫法不同
                    bool artifact = own.Type == ErrorType.WrongPosition && sIds.Contains(own.StdElementId) && tIds.Contains(own.StuElementId);
                    own.Type = ErrorType.WrongAttr;
                    own.Magnitude = double.NaN;
                    if (own.DiffKeys == null) own.DiffKeys = new List<string>();
                    if (!own.DiffKeys.Contains(DRAW_KEY)) own.DiffKeys.Insert(0, DRAW_KEY);
                    own.Detail = artifact ? $"\u3010{own.Category}\u3011\u756b\u6cd5\u548c\u6a19\u6e96\u4e0d\u540c\uff1a" + piece : own.Detail + "\uff1b\u756b\u6cd5\u4e5f\u548c\u6a19\u6e96\u4e0d\u540c\uff1a" + piece;
                    own.Related.AddRange(ms);
                    own.Related.AddRange(xs);
                    continue;
                }

                var s0 = stdWalls[sIdx[0]];
                var t0 = stuWalls[tIdx[0]];
                var leader = ms.Count > 0 ? ms[0] : new CompareError
                {
                    Category = s0.Category, X = s0.X, Y = s0.Y, Z = s0.Z, Level = s0.Level, StdElementId = s0.Id,
                    HostId = s0.HostId, CategoryKey = s0.CategoryKey, FamilyName = s0.FamilyName, FamilyType = s0.FamilyType,
                    Group = GroupOf(KeyOf(s0))
                };
                var partner = xs.Count > 0 ? xs[0] : new CompareError
                {
                    X = t0.X, Y = t0.Y, Z = t0.Z, StuElementId = t0.Id,
                    RawStudentX = stuById.TryGetValue(t0.Id, out var r0) ? r0.X : t0.X,
                    RawStudentY = r0 != null ? r0.Y : t0.Y,
                    RawStudentZ = r0 != null ? r0.Z : t0.Z
                };
                var err = PairError(leader, partner, new List<string> { DRAW_KEY },
                    $"\u3010{leader.Category}\u3011\u756b\u6cd5\u548c\u6a19\u6e96\u4e0d\u540c\uff1a" + piece);
                err.Related.AddRange(ms.Skip(ms.Count > 0 ? 1 : 0));
                err.Related.AddRange(xs.Skip(xs.Count > 0 ? 1 : 0));
                toAdd.Add(err);
            }
            if (sameSplit.Count > 0 && notices != null)
                notices.Add($"\u63d0\u9192\uff08\u4e0d\u6263\u5206\uff09\uff1a\u6709 {sameSplit.Values.Sum()} \u6bb5\u7246\u548c\u6a19\u6e96\u7684\u5206\u6bb5\u65b9\u5f0f\u4e0d\u540c\uff08\u4f8b\u5982\u5728\u9580\u53e3\u6216\u67f1\u5b50\u8655\u65b7\u958b\u3001\u6216\u5408\u6210\u4e00\u9762\uff09\uff0c\u756b\u7684\u7bc4\u570d\u4e00\u6a23\uff0c\u4e0d\u7b97\u932f\uff08" +
                            string.Join("\u3001", sameSplit.Select(kv => kv.Key + " " + kv.Value)) + "\uff09");
        }

        // 一組牆投影到 axis 那面牆的方向上，合起來蓋住的長度
        private static List<(double A, double B)> Intervals(ElementSnapshot axis, IEnumerable<ElementSnapshot> walls)
        {
            TryAxis(axis, out double ux, out double uy, out _);
            var list = walls.Select(w =>
            {
                double t0 = (w.StartX - axis.StartX) * ux + (w.StartY - axis.StartY) * uy;
                double t1 = (w.EndX - axis.StartX) * ux + (w.EndY - axis.StartY) * uy;
                return (Math.Min(t0, t1), Math.Max(t0, t1));
            }).OrderBy(p => p.Item1).ToList();
            var merged = new List<(double A, double B)>();
            foreach (var p in list)
            {
                if (merged.Count > 0 && p.Item1 <= merged[merged.Count - 1].B)
                    merged[merged.Count - 1] = (merged[merged.Count - 1].A, Math.Max(merged[merged.Count - 1].B, p.Item2));
                else
                    merged.Add((p.Item1, p.Item2));
            }
            return merged;
        }

        private static double UnionOnAxis(ElementSnapshot axis, IEnumerable<ElementSnapshot> walls) =>
            Intervals(axis, walls).Sum(p => p.B - p.A);

        private static double CommonOnAxis(ElementSnapshot axis, IEnumerable<ElementSnapshot> a, IEnumerable<ElementSnapshot> b)
        {
            var ia = Intervals(axis, a);
            var ib = Intervals(axis, b);
            double sum = 0;
            foreach (var p in ia)
                foreach (var q in ib)
                    sum += Math.Max(0, Math.Min(p.B, q.B) - Math.Max(p.A, q.A));
            return sum;
        }

        private static bool IsStubWall(ElementSnapshot e) =>
            KeyOf(e) == "OST_Walls" && HasNum(e, THICK_KEY) && TryAxis(e, out _, out _, out double len) && len < 2 * e.Nums[THICK_KEY];

        private static double Length(ElementSnapshot e) => TryAxis(e, out _, out _, out double len) ? len : 0;

        // 兩面牆在同一直線上（平行 2° 內、側向距離在牆厚或 15cm 內、底部高度差 30cm 內、厚度相同）時重疊的長度；
        // 重疊不到較短那一面的一半回傳 0
        private static double LineOverlap(ElementSnapshot a, ElementSnapshot b)
        {
            if (!TryAxis(a, out double ux, out double uy, out double la) || !TryAxis(b, out double vx, out double vy, out double lb)) return 0;
            if (Math.Abs(ux * vy - uy * vx) > 0.035) return 0;
            if (Math.Abs(a.Z - b.Z) > 300.0) return 0;
            double ta = HasNum(a, THICK_KEY) ? a.Nums[THICK_KEY] : 0, tb = HasNum(b, THICK_KEY) ? b.Nums[THICK_KEY] : 0;
            if (ta > 0 && tb > 0 && Math.Abs(ta - tb) > 30.0) return 0;
            double mx = (b.StartX + b.EndX) / 2 - a.StartX, my = (b.StartY + b.EndY) / 2 - a.StartY;
            if (Math.Abs(mx * uy - my * ux) > Math.Max(150.0, Math.Max(ta, tb))) return 0;
            double t0 = (b.StartX - a.StartX) * ux + (b.StartY - a.StartY) * uy;
            double t1 = (b.EndX - a.StartX) * ux + (b.EndY - a.StartY) * uy;
            double ov = Math.Min(la, Math.Max(t0, t1)) - Math.Max(0, Math.Min(t0, t1));
            return ov >= 0.5 * Math.Min(la, lb) ? ov : 0;
        }

        private static string PositionDetail(CompareError std, CompareError stu)
        {
            double dx = stu.X - std.X, dy = stu.Y - std.Y, dz = stu.Z - std.Z;
            if (Math.Sqrt(dx * dx + dy * dy) < HeightOnlyHorizontalTol && Math.Abs(dz) >= 1.0)
            {
                string dir = dz > 0 ? "\u9ad8\u4e86" : "\u4f4e\u4e86";
                // 柱的高度用外框中心：柱頂或柱底設錯，中心高度就會變
                string hint = KeyOf(std) == "OST_StructuralColumns" ? "\uff08\u67f1\u7684\u4e2d\u5fc3\u9ad8\u5ea6\u4e0d\u540c\uff0c\u53ef\u80fd\u662f\u67f1\u9802\u6216\u67f1\u5e95\u7684\u9ad8\u5ea6\u8a2d\u932f\uff09" : "";
                return $"\u3010{std.Category}\u3011\u6a19\u9ad8\u4e0d\u540c\uff1a\u61c9\u70ba Z={std.Z:F0}\uff0c\u5b78\u751f\u653e\u5728 Z={stu.Z:F0}\uff08{dir} {Math.Abs(dz):F0} mm\uff09{hint}\uff08\u6a13\u5c64\uff1a{std.Level}\uff09";
            }
            return $"\u3010{std.Category}\u3011\u4f4d\u7f6e\u504f\u79fb\uff0c\u61c9\u5728 X={std.X:F0}, Y={std.Y:F0}\uff0c\u5b78\u751f\u653e\u5728 X={stu.X:F0}, Y={stu.Y:F0}" +
                   (Math.Abs(dz) > 100 ? $"\uff1b\u9ad8\u5ea6\u61c9\u70ba Z={std.Z:F0}\uff0c\u5b78\u751f\u653e\u5728 Z={stu.Z:F0}\uff08\u6a13\u5c64\uff1a{std.Level}\uff09" : "");
        }

        // 顯示用：「族群 類型」（系統族群或族群名稱跟類型一樣時只顯示類型）
        private static string Describe(ElementSnapshot el)
        {
            if (string.IsNullOrEmpty(el.FamilyName) || el.FamilyName == el.FamilyType) return el.FamilyType;
            return $"{el.FamilyName} {el.FamilyType}";
        }

        // 類別比對用的鍵：有類別代碼用代碼（不受 Revit 介面語言影響），舊的快照沒有代碼就用類別名稱
        private static string KeyOf(ElementSnapshot el) =>
            string.IsNullOrEmpty(el.CategoryKey) ? el.Category : el.CategoryKey;

        private static string KeyOf(CompareError err) =>
            string.IsNullOrEmpty(err.CategoryKey) ? err.Category : err.CategoryKey;

        // 原本就有比對的 6 個類別
        private static readonly HashSet<string> LegacyKeys = new HashSet<string>
        {
            "OST_StructuralColumns", "OST_StructuralFraming", "OST_Walls", "OST_Floors", "OST_Doors", "OST_Windows",
            "\u7d50\u69cb\u67f1", "\u7d50\u69cb\u69cb\u67b6", "\u7246", "\u6a13\u677f", "\u9580", "\u7a97"
        };

        private static bool IsLegacy(string key) => LegacyKeys.Contains(key ?? "");

        // 構件類別篩選，依照 Revit「篩選清單」的專業分類（建築、結構、機械、電氣、配管、基礎結構）。
        // 跟 Revit 一樣，一個類別可以同時屬於好幾個專業（例如牆、樓板是建築也是結構）。
        // Revit API 讀不到這份分類，所以寫在這裡；沒列到的類別歸在建築。
        private const string ARCH = "\u5efa\u7bc9", STRU = "\u7d50\u69cb", MECH = "\u6a5f\u68b0",
            ELEC = "\u96fb\u6c23", PIPE = "\u914d\u7ba1", INFRA = "\u57fa\u790e\u7d50\u69cb";

        public static string[] DisciplinesOf(string key)
        {
            switch (key ?? "")
            {
                case "OST_Walls": case "OST_Floors": case "OST_ShaftOpening":
                case "\u7246": case "\u6a13\u677f":
                    return new[] { ARCH, STRU };
                case "OST_StructuralColumns": case "OST_StructuralFraming": case "OST_StructuralFoundation":
                case "\u7d50\u69cb\u67f1": case "\u7d50\u69cb\u69cb\u67b6":
                    return new[] { STRU };
                case "OST_GenericModel":
                    return new[] { ARCH, STRU, MECH, ELEC, PIPE };
                case "OST_PlumbingFixtures":
                    return new[] { ARCH, PIPE };
                case "OST_MechanicalEquipment":
                    return new[] { MECH, PIPE };
                case "OST_LightingFixtures":
                    return new[] { ARCH, ELEC };
                case "OST_ElectricalEquipment": case "OST_ElectricalFixtures": case "OST_Conduit": case "OST_CableTray":
                    return new[] { ELEC };
                case "OST_DuctCurves": case "OST_FlexDuctCurves":
                    return new[] { MECH };
                case "OST_PipeCurves": case "OST_FlexPipeCurves":
                    return new[] { PIPE };
                case "OST_Toposolid": case "OST_Topography":
                    return new[] { ARCH, INFRA };
                default:   // 門、窗、屋頂、天花板、坡道、樓梯、欄杆扶手、帷幕、家具、櫥櫃、特製設備…
                    return new[] { ARCH };
            }
        }

        // 錯誤的「分組」欄位（Excel 報告也用）：所屬專業用「、」連接
        public static string GroupOf(string key) => string.Join("\u3001", DisciplinesOf(key));

        // 錯誤是否屬於面板選的專業
        public static bool InGroup(CompareError e, string group) =>
            group == ALL_GROUPS || (e.Group ?? "").Split('\u3001').Contains(group);

        // 旋轉角差（0~180°）。線型構件（牆、梁、管線）從哪一端開始畫都一樣，只比到 90°
        private static double RotationDiff(ElementSnapshot a, ElementSnapshot b)
        {
            double d = Math.Abs(a.Rotation - b.Rotation) % 360;
            if (d > 180) d = 360 - d;
            if (a.IsLinear && b.IsLinear && d > 90) d = 180 - d;

            // 柱、獨立基礎是對稱的：矩形轉 180 度、正方形轉 90 度外形完全一樣，圓柱怎麼轉都一樣，不算旋轉錯誤
            double sym = SymmetryAngle(a);
            if (sym != 0 && SymmetryAngle(b) != 0)
            {
                if (sym < 0) return 0;
                d %= sym;
                if (d > sym / 2) d = sym - d;
            }
            return d;
        }

        // 轉幾度後外形完全一樣：矩形柱 180、正方形柱 90（類型名稱例如「40 x 40cm」）、圓柱 -1（任何角度）；
        // 不是柱或基礎回傳 0（門窗、衛浴、設備轉 180 度方向就反了，照常算旋轉錯誤）
        private static double SymmetryAngle(ElementSnapshot e)
        {
            string key = KeyOf(e);
            if (key != "OST_StructuralColumns" && key != "OST_Columns" && key != "OST_StructuralFoundation" &&
                key != "\u7d50\u69cb\u67f1" && key != "\u67f1")
                return 0;
            string name = (e.FamilyName ?? "") + " " + (e.FamilyType ?? "");
            if (name.Contains("\u5713") || name.IndexOf("round", StringComparison.OrdinalIgnoreCase) >= 0)
                return -1;
            var m = System.Text.RegularExpressions.Regex.Match(e.FamilyType ?? "",
                @"(\d+(?:\.\d+)?)\s*[xX\u00d7*]\s*(\d+(?:\.\d+)?)");
            if (m.Success && m.Groups[1].Value == m.Groups[2].Value) return 90;
            return 180;
        }

        private static List<ElementSnapshot> FilterByFloor(List<ElementSnapshot> elements, HashSet<string> floorSet)
        {
            if (floorSet == null)
                return new List<ElementSnapshot>(elements);

            return elements.FindAll(el => floorSet.Contains(el.Level ?? ""));
        }

        // 樓層範圍：「B1～FL3」＝由下往上 B1 到 FL3 的每一層（分階段作業用同一個標準模型時，只比對、只評分這幾層）
        public const string FLOOR_RANGE_SEP = "\uff5e";   // ～

        // 依高程由下往上排樓層（快照有樓層高程就用高程，舊快照用構件的高度）
        public static List<string> OrderFloors(IEnumerable<string> floors,
            Dictionary<string, (double MinZ, double MaxZ)> floorRanges, List<LevelSnapshot> levels)
        {
            double Elev(string f)
            {
                var lv = levels?.FirstOrDefault(l => l.Name == f);
                if (lv != null) return lv.Elevation;
                if (floorRanges != null && floorRanges.TryGetValue(f, out var r)) return r.MinZ + 300;
                return 0;
            }
            return floors.Distinct().OrderBy(Elev).ThenBy(f => f, StringComparer.Ordinal).ToList();
        }

        // 選的樓層包含哪幾層；全部樓層回傳 null
        public static HashSet<string> FloorsOf(string selectedFloor,
            Dictionary<string, (double MinZ, double MaxZ)> floorRanges, List<LevelSnapshot> levels)
        {
            if (string.IsNullOrEmpty(selectedFloor) || selectedFloor == ALL_FLOORS) return null;
            int sep = selectedFloor.IndexOf(FLOOR_RANGE_SEP, StringComparison.Ordinal);
            if (sep < 0 || floorRanges == null) return new HashSet<string> { selectedFloor };
            string from = selectedFloor.Substring(0, sep), to = selectedFloor.Substring(sep + FLOOR_RANGE_SEP.Length);
            var order = OrderFloors(floorRanges.Keys, floorRanges, levels);
            int a = order.IndexOf(from), b = order.IndexOf(to);
            if (a < 0 || b < 0) return new HashSet<string> { selectedFloor };
            if (a > b) { int t = a; a = b; b = t; }
            return new HashSet<string>(order.Skip(a).Take(b - a + 1));
        }

        private XYZOffset CalcOffset(ModelSnapshot standard, ModelSnapshot student)
        {
            // 配對投票：拿同類別的每一對構件（標準 × 學生）各算一個候選偏移，
            // 選「套用後能對上最多構件」的那個。不受建模順序影響，
            // 學生少幾根或多幾根構件也不會把偏移拉走（平均座標會被拉偏）。
            // 優先用結構柱投票；沒有柱的樓層（例如屋頂層）改用梁、牆、樓板
            var priority = new List<string>
            {
                "OST_StructuralColumns", "\u7d50\u69cb\u67f1", "OST_StructuralFraming", "\u7d50\u69cb\u69cb\u67b6",
                "OST_Walls", "\u7246", "OST_Floors", "\u6a13\u677f"
            };
            foreach (var el in standard.Elements)
                if (!priority.Contains(KeyOf(el))) priority.Add(KeyOf(el));

            foreach (var key in priority)
            {
                var stdEls = standard.Elements.FindAll(e => KeyOf(e) == key);
                var stuEls = student.Elements.FindAll(e => KeyOf(e) == key);
                if (stdEls.Count == 0 || stuEls.Count == 0) continue;
                return VoteOffset(stdEls, stuEls, Math.Max(GetTolerance(key), ToleranceFor(SystemDefault, key)));
            }
            return new XYZOffset { X = 0, Y = 0, Z = 0 };
        }

        private XYZOffset VoteOffset(List<ElementSnapshot> std, List<ElementSnapshot> stu, double tolerance)
        {
            XYZOffset best = null;
            int bestScore = -1;
            double bestResidual = double.MaxValue;

            // 第一步（快速篩選）：每一對構件的偏移量丟進邊長 = 容許值的格子裡投票，
            // 正確的偏移會讓大部分構件對落在同一格。只挑票數最高的幾格當候選，
            // 不必對每一對都做完整比對（構件上百個時，原本的做法要算好幾分鐘）
            var bins = new Dictionary<(long X, long Y, long Z), Bin>();
            foreach (var s in std)
            {
                foreach (var t in stu)
                {
                    double ox = s.X - t.X, oy = s.Y - t.Y, oz = s.Z - t.Z;
                    var key = (Cell(ox, tolerance), Cell(oy, tolerance), Cell(oz, tolerance));
                    Bin b;
                    if (!bins.TryGetValue(key, out b)) { b = new Bin(); bins[key] = b; }
                    b.Count++; b.SumX += ox; b.SumY += oy; b.SumZ += oz;
                }
            }

            // 每格的票數連同周圍 26 格一起算（避免正確偏移剛好落在格線上被拆票），
            // 候選偏移取這一區所有構件對的平均
            var ranked = new List<((long X, long Y, long Z) Key, int Votes, XYZOffset Offset)>();
            foreach (var key in bins.Keys)
            {
                int votes = 0;
                double sx0 = 0, sy0 = 0, sz0 = 0;
                for (long dx = -1; dx <= 1; dx++)
                    for (long dy = -1; dy <= 1; dy++)
                        for (long dz = -1; dz <= 1; dz++)
                        {
                            Bin nb;
                            if (!bins.TryGetValue((key.X + dx, key.Y + dy, key.Z + dz), out nb)) continue;
                            votes += nb.Count; sx0 += nb.SumX; sy0 += nb.SumY; sz0 += nb.SumZ;
                        }
                ranked.Add((key, votes, new XYZOffset { X = sx0 / votes, Y = sy0 / votes, Z = sz0 / votes }));
            }
            // 票數高的優先；同票時依格子座標排序，確保結果與構件順序無關
            ranked.Sort((a, b) =>
            {
                if (a.Votes != b.Votes) return b.Votes.CompareTo(a.Votes);
                if (a.Key.X != b.Key.X) return a.Key.X.CompareTo(b.Key.X);
                if (a.Key.Y != b.Key.Y) return a.Key.Y.CompareTo(b.Key.Y);
                return a.Key.Z.CompareTo(b.Key.Z);
            });

            // 第二步：只對前幾名候選做完整比對，選能對上最多構件的
            for (int k = 0; k < Math.Min(VOTE_CANDIDATES, ranked.Count); k++)
            {
                {
                    var cand = ranked[k].Offset;
                    int score;
                    double residual;
                    ScoreOffset(std, stu, cand, tolerance, out score, out residual);

                    // 得票相同時取殘差較小者，再相同時取偏移量較小者，確保結果與順序無關
                    bool better = score > bestScore
                        || (score == bestScore && residual < bestResidual - 1e-6)
                        || (score == bestScore && Math.Abs(residual - bestResidual) <= 1e-6 && Length(cand) < Length(best));
                    if (better)
                    {
                        best = cand;
                        bestScore = score;
                        bestResidual = residual;
                    }
                }
            }

            // 微調：用對上的構件的平均差修正偏移，讓結果更精準
            // 先找「最多構件共同的偏移」（四捨五入到 1 mm），再平均跟它差不到 1 mm 的構件：
            // 少數被移動過的構件不會把整棟的偏移拉偏（容差很小時，偏移差一點點就會全部對不上）
            var diffs = new List<XYZOffset>();
            foreach (var s in std)
            {
                var t = Nearest(s, stu, best, tolerance);
                if (t == null) continue;
                diffs.Add(new XYZOffset { X = s.X - t.X, Y = s.Y - t.Y, Z = s.Z - t.Z });
            }
            if (diffs.Count == 0) return best;
            var mode = diffs.GroupBy(o => new { X = Math.Round(o.X), Y = Math.Round(o.Y), Z = Math.Round(o.Z) })
                .OrderByDescending(g => g.Count()).ThenBy(g => g.Key.X).ThenBy(g => g.Key.Y).ThenBy(g => g.Key.Z)
                .First().Key;
            var near = diffs.Where(o => Math.Abs(o.X - mode.X) <= 1 && Math.Abs(o.Y - mode.Y) <= 1 && Math.Abs(o.Z - mode.Z) <= 1).ToList();
            return new XYZOffset { X = near.Average(o => o.X), Y = near.Average(o => o.Y), Z = near.Average(o => o.Z) };
        }

        private const int VOTE_CANDIDATES = 10;

        private class Bin
        {
            public int Count;
            public double SumX, SumY, SumZ;
        }

        private static long Cell(double v, double size)
        {
            return (long)Math.Floor(v / size);
        }

        // 套用偏移後，有幾個標準構件在容許範圍內找得到學生構件，以及其距離總和
        private void ScoreOffset(List<ElementSnapshot> std, List<ElementSnapshot> stu, XYZOffset d,
            double tolerance, out int score, out double residual)
        {
            score = 0;
            residual = 0;
            foreach (var s in std)
            {
                var t = Nearest(s, stu, d, tolerance);
                if (t == null) continue;
                score++;
                residual += Dist(s, t, d);
            }
        }

        private ElementSnapshot Nearest(ElementSnapshot s, List<ElementSnapshot> stu, XYZOffset d, double tolerance)
        {
            ElementSnapshot best = null;
            double bestDist = double.MaxValue;
            foreach (var t in stu)
            {
                double xy = Math.Sqrt(Math.Pow(t.X + d.X - s.X, 2) + Math.Pow(t.Y + d.Y - s.Y, 2));
                double z = Math.Abs(t.Z + d.Z - s.Z);
                if (xy > tolerance || z > tolerance) continue;
                double dist = Math.Sqrt(xy * xy + z * z);
                if (dist < bestDist) { bestDist = dist; best = t; }
            }
            return best;
        }

        private double Dist(ElementSnapshot s, ElementSnapshot t, XYZOffset d)
        {
            return Math.Sqrt(Math.Pow(t.X + d.X - s.X, 2) + Math.Pow(t.Y + d.Y - s.Y, 2) + Math.Pow(t.Z + d.Z - s.Z, 2));
        }

        private double Length(XYZOffset d)
        {
            if (d == null) return double.MaxValue;
            return Math.Sqrt(d.X * d.X + d.Y * d.Y + d.Z * d.Z);
        }

        private ModelSnapshot ApplyOffset(ModelSnapshot student, XYZOffset offset)
        {
            var corrected = new ModelSnapshot { ModelName = student.ModelName };
            foreach (var el in student.Elements)
            {
                corrected.Elements.Add(new ElementSnapshot
                {
                    Id = el.Id,
                    Category = el.Category,
                    CategoryKey = el.CategoryKey,
                    X = el.X + offset.X,
                    Y = el.Y + offset.Y,
                    Z = el.Z + offset.Z,
                    FamilyName = el.FamilyName,
                    FamilyType = el.FamilyType,
                    Material = el.Material,
                    MaterialSig = el.MaterialSig,
                    Width = el.Width,
                    Height = el.Height,
                    Depth = el.Depth,
                    Rotation = el.Rotation,
                    IsLinear = el.IsLinear,
                    Level = el.Level,
                    HostId = el.HostId,
                    StartX = el.StartX + offset.X,
                    StartY = el.StartY + offset.Y,
                    StartZ = el.StartZ + offset.Z,
                    EndX = el.EndX + offset.X,
                    EndY = el.EndY + offset.Y,
                    EndZ = el.EndZ + offset.Z,
                    BoxMinX = el.BoxMinX + offset.X,
                    BoxMinY = el.BoxMinY + offset.Y,
                    BoxMinZ = el.BoxMinZ + offset.Z,
                    BoxMaxX = el.BoxMaxX + offset.X,
                    BoxMaxY = el.BoxMaxY + offset.Y,
                    BoxMaxZ = el.BoxMaxZ + offset.Z,


                    Nums = el.Nums,
                    Texts = el.Texts
                });
            }
            return corrected;
        }

        // 位置容許誤差（mm）：超過就算「找不到」（再看附近有沒有同一個構件，判斷是不是放錯位置）
        private static double GetTolerance(string key) => ToleranceFor(T, key);

        private static double ToleranceFor(ToleranceSettings t, string key)
        {
            switch (key ?? "")
            {
                case "OST_StructuralFraming": case "\u7d50\u69cb\u69cb\u67b6":
                    return t.Framing;
                case "OST_Floors": case "\u6a13\u677f": case "OST_Walls": case "\u7246":
                case "OST_Roofs": case "OST_Ceilings": case "OST_Toposolid": case "OST_Topography": case "OST_Ramps":
                case "OST_StairsRailing":   // 欄杆很長、用外框中心定位，延伸段重新生成時中心容易移動 200~300mm
                    return t.Large;
                case "OST_Stairs": case "OST_ShaftOpening":
                    return t.Stairs;   // 樓梯用外框中心定位，改級高或梯段寬度時中心會小幅移動

                case "OST_PlumbingFixtures": case "OST_Furniture": case "OST_FurnitureSystems":
                case "OST_SpecialityEquipment": case "OST_GenericModel": case "OST_Casework":
                case "OST_LightingFixtures": case "OST_ElectricalFixtures": case "OST_ElectricalEquipment":
                case "OST_MechanicalEquipment": case "OST_Planting": case "OST_Entourage": case "OST_Parking":
                case "OST_PipeCurves": case "OST_DuctCurves": case "OST_Conduit": case "OST_CableTray":
                    return t.Equipment;
                default:
                    return t.Default;    // 柱、門、窗等
            }
        }


        private static bool SameType(ElementSnapshot a, ElementSnapshot b) =>
            SameFamilyName(a.FamilyName, b.FamilyName) &&
            (SameTypeName(a.FamilyType, b.FamilyType, AnyOrderDims(a)) || SameBuild(a, b) || SameSize(a, b));

        // 衛浴、設備、坡道等記錄了外觀大小（長、寬、高）：兩邊大小一樣就是同一個類型，名稱不用比（新版快照才有）
        private static readonly string[] SizeKeys = { "\u5916\u89c0\u9577", "\u5916\u89c0\u5bec", "\u5916\u89c0\u9ad8" };   // 外觀長、外觀寬、外觀高

        private static bool SameSize(ElementSnapshot a, ElementSnapshot b) =>
            SizeKeys.All(k => HasNum(a, k) && HasNum(b, k) && Math.Abs(a.Nums[k] - b.Nums[k]) <= Math.Max(T.Shape, 15.0));

        // 類型名稱不同、但比對的是尺寸的構件尺寸相同（牆、樓板厚度相同；門窗寬、高相同）：配對時也算同一種類型
        //   例：標準「RC 牆 12cm」、學生「Generic - 12cm」
        private static bool SameBuild(ElementSnapshot a, ElementSnapshot b)
        {
            if (!NameFree(a, b) || HasShape(a)) return false;
            foreach (var key in new[] { THICK_KEY, WIDTH_KEY, HEIGHT_KEY })
            {
                bool ha = HasNum(a, key), hb = HasNum(b, key);
                if (ha != hb) return false;
                if (ha && Math.Abs(a.Nums[key] - b.Nums[key]) > 1.0) return false;
            }
            return true;
        }

        // 類型名稱裡的尺寸可以前後對調（「1230 mmx720 mm」＝「72 x 123 cm」）；柱、梁的寬 x 深有方向性，不行
        private static bool AnyOrderDims(ElementSnapshot e) => !IsColumnLike(e) && KeyOf(e) != "OST_StructuralFraming";

        // 英文版 Revit 的族群、材質、類型用字 → 中文版的對照（比對時兩邊都換成英文字詞）
        private static readonly string[][] NameWords =
        {
            new[] { "\u6df7\u51dd\u571f", "concrete" },
            new[] { "\u77e9\u5f62", "rectangular" },
            new[] { "\u5713\u5f62", "round" },
            new[] { "\u6b63\u65b9\u5f62", "square" },
            new[] { "\u67f1", "column" },
            new[] { "\u6a11", "beam" },
            new[] { "\u6881", "beam" },
            new[] { "\u57fa\u8173", "footing" },
            new[] { "\u4e00\u822c\u6a21\u578b", "generic models" },
            new[] { "\u516c\u7528", "public" },
            new[] { "\u516c\u5171", "public" },
            new[] { "\u79c1\u7528", "private" },
            new[] { "\u79c1\u4eba", "private" },
            new[] { "\u8349\u5730", "grass land" },
            new[] { "\u92fc", "steel" },
            new[] { "\u6728\u6750", "wood" },
            new[] { "\u73bb\u7483", "glass" },
            new[] { "\u78da\u77f3", "masonry" },
            new[] { "\u96dc\u9805", "miscellaneous" },
            new[] { "\u901a\u7528", "generic" },
            new[] { "\u6cb9\u6f06", "paint" },
            new[] { "\u5851\u81a0", "plastic" },
            new[] { "\u91d1\u5c6c", "metal" },
            new[] { "\u77f3\u6750", "stone" },
            new[] { "\u9676\u74f7", "ceramic" },
            new[] { "\u5176\u4ed6", "other" }
        };

        private static string TranslateWords(string s)
        {
            string t = (s ?? "").ToLowerInvariant();
            foreach (var w in NameWords) t = t.Replace(w[0], " " + w[1] + " ");
            return t;
        }

        // 族群名稱的「字詞組合」：去掉公制族群的 M_ 前綴、翻成英文、拆成字詞後排序
        //   例：「混凝土柱-矩形」＝「Concrete-Rectangular-Column」＝「M_Concrete-Rectangular-Column」
        private static string FamilyKey(string s)
        {
            lock (familyKeyCache)
                if (familyKeyCache.TryGetValue(s ?? "", out string cached)) return cached;
            string result = FamilyKeyCore(s);
            lock (familyKeyCache)
            {
                if (familyKeyCache.Count > 20000) familyKeyCache.Clear();
                familyKeyCache[s ?? ""] = result;
            }
            return result;
        }

        private static string FamilyKeyCore(string s)
        {
            string t = Regex.Replace((s ?? "").Trim(), @"^[mM]_", "");
            var words = Regex.Split(TranslateWords(t), @"[^\p{L}\p{N}]+").Where(w => w.Length > 0).OrderBy(w => w, StringComparer.Ordinal);
            return string.Join(" ", words);
        }

        // 族群名稱：寫法、中英文版、重複載入時 Revit 自動加的編號（「混凝土樑-矩形1」＝「混凝土樑-矩形」）不算不同
        public static bool SameFamilyName(string a, string b) =>
            NormalizeName(a) == NormalizeName(b) || FamilyKey(a) == FamilyKey(b) ||
            FamilyKey(StripFamilyCopy(a)) == FamilyKey(StripFamilyCopy(b));

        private static string StripFamilyCopy(string s) =>
            Regex.Replace(StripCopyNumber(s), @"(?<=[\p{L}])\d+$", "");

        // 名稱的寫法差異不算錯（個人習慣）：大小寫、空白、「x / X / \u00d7 / *」、數字後面的 cm、mm
        //   例：「35 x 60cm」「35x60」「35*60cm」都是同一個類型
        public static string NormalizeName(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            string t = Regex.Replace(s.Trim().ToLowerInvariant(), @"\s+", "");
            t = Regex.Replace(t, "[\u00d7*\uff0a]", "x");
            return Regex.Replace(t, @"(?<=\d)(cm|mm)", "");
        }

        // Revit 複製類型時自動加的編號（「草地 - 6000mm 2」）
        //   中文名稱後面直接接編號也算（「…連續樓梯欄杆2」）
        private static string StripCopyNumber(string s) =>
            Regex.Replace(Regex.Replace((s ?? "").Trim(), @"(?<=[^\d\sxX\u00d7*])\s+\d+$", ""), @"(?<=[\u4e00-\u9fff])\d+$", "");

        // 類型名稱相同（寫法差異、複製類型的編號、中英文版用字、尺寸單位不算不同）
        public static bool SameTypeName(string a, string b) => SameTypeName(a, b, false);

        // 名稱比對要跑好幾個正規表示式，配對時同一組名稱會比很多次：記住結果
        private static readonly Dictionary<string, bool> typeNameCache = new Dictionary<string, bool>();
        private static readonly Dictionary<string, string> familyKeyCache = new Dictionary<string, string>();

        public static bool SameTypeName(string a, string b, bool anyOrder)
        {
            string key = (anyOrder ? "1" : "0") + "\u0001" + (a ?? "") + "\u0001" + (b ?? "");
            lock (typeNameCache)
                if (typeNameCache.TryGetValue(key, out bool cached)) return cached;
            bool result = SameTypeNameCore(a, b, anyOrder);
            lock (typeNameCache)
            {
                if (typeNameCache.Count > 20000) typeNameCache.Clear();
                typeNameCache[key] = result;
            }
            return result;
        }

        private static bool SameTypeNameCore(string a, string b, bool anyOrder)
        {
            string na = NormalizeName(a), nb = NormalizeName(b);
            if (na == nb || NormalizeName(StripCopyNumber(a)) == nb || na == NormalizeName(StripCopyNumber(b))) return true;
            if (NormalizeName(UsageFree(StripCopyNumber(a))) == NormalizeName(UsageFree(StripCopyNumber(b)))) return true;
            return SameDims(StripCopyNumber(a), StripCopyNumber(b), anyOrder);
        }

        // 衛浴設備類型的 Public／Private（公用／私用）先不分：外觀相同，只差設備的給排水資料
        private static string UsageFree(string s) => Regex.Replace(TranslateWords(s), @"\b(public|private)\b", " ");

        // 類型名稱拆成「尺寸（換成 mm）」和「其他字詞」：
        //   「1230 mmx720 mm - Public」→ 1230、720（Public／Private 不算字詞）；「72 x 123 cm」→ 720、1230；「Grass land 600cm」→ 6000 ＋ grassland
        // 尺寸相同、其他字詞相同（或有一邊只寫尺寸）就是同一個類型
        private static bool SameDims(string a, string b, bool anyOrder)
        {
            var da = Dims(a, out string wa, out bool ua);
            var db = Dims(b, out string wb, out bool ub);
            if (da.Count == 0 || da.Count != db.Count) return false;
            if (wa != wb && wa.Length > 0 && wb.Length > 0) return false;
            if (DimsMatch(da, db, anyOrder)) return true;
            // 一邊沒寫單位（「40 x 70」）、另一邊有寫（「_40*70cm」）：沒寫單位的當成公分
            if (ua && !ub) return DimsMatch(da, db.Select(v => v * 10).ToList(), anyOrder);
            if (ub && !ua) return DimsMatch(da.Select(v => v * 10).ToList(), db, anyOrder);
            return false;
        }

        private static bool DimsMatch(List<double> a, List<double> b, bool anyOrder)
        {
            var x = new List<double>(a);
            var y = new List<double>(b);
            if (anyOrder) { x.Sort(); y.Sort(); }
            for (int i = 0; i < x.Count; i++)
                if (Math.Abs(x[i] - y[i]) > 0.5) return false;
            return true;
        }

        private static List<double> Dims(string s, out string words, out bool hasUnit)
        {
            string t = Regex.Replace(UsageFree(s), "[\u00d7*\uff0a]", "x");
            var ms = Regex.Matches(t, @"(\d+(?:\.\d+)?)\s*(mm|cm)?");
            var values = new List<double>();
            var units = new List<string>();
            foreach (Match m in ms)
            {
                values.Add(double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture));
                units.Add(m.Groups[2].Success ? m.Groups[2].Value : null);
            }
            // 沒寫單位的數字用後面最近一個有寫的單位（「72 x 123 cm」的 72 也是 cm）
            string next = null;
            hasUnit = false;
            for (int i = values.Count - 1; i >= 0; i--)
            {
                if (units[i] != null) next = units[i];
                else units[i] = next;
                if (units[i] != null) hasUnit = true;
                if (units[i] == "cm") values[i] *= 10;
            }
            // 尺寸之間的「x」不算字詞
            string rest = Regex.Replace(Regex.Replace(t, @"(\d+(?:\.\d+)?)\s*(mm|cm)?", " "), @"(?<!\p{L})x(?!\p{L})", " ");
            words = Regex.Replace(rest, @"[^\p{L}]+", "");
            return values;
        }

        private static readonly string FAMILY_KEY = "\u65cf\u7fa4";    // 族群
        private static readonly string THICK_KEY = "\u539a\u5ea6";     // 厚度
        private static readonly string HEIGHT_KEY = "\u9ad8\u5ea6";    // 高度
        private static readonly string WALL_HEIGHT_KEY = "\u7246\u9ad8";   // 牆高
        private static readonly string TYPE_KEY = "\u985e\u578b";      // 類型
        private static readonly string DRAW_KEY = "\u756b\u6cd5";      // 畫法
        private static readonly string WIDTH_KEY = "\u5bec\u5ea6";     // 寬度
        private static readonly string FacingKey = "\u5167\u5916\u7ffb\u8f49";   // 內外翻轉
        private static readonly string HandKey = "\u5de6\u53f3\u7ffb\u8f49";     // 左右翻轉
        private static readonly string YesText = "\u662f";

        private static bool HasFlips(ElementSnapshot e) =>
            e.Texts != null && e.Texts.ContainsKey(FacingKey) && e.Texts.ContainsKey(HandKey);

        private static double FlipAngle(ElementSnapshot e, string key) =>
            e.Texts != null && e.Texts.TryGetValue(key, out var v) && v == YesText ? 180 : 0;

        private static double AngleDiff(double a, double b)
        {
            double d = Math.Abs(a - b) % 360;
            return d > 180 ? 360 - d : d;
        }

        private static bool IsColumnLike(ElementSnapshot e)
        {
            string k = KeyOf(e);
            return k == "OST_StructuralColumns" || k == "OST_Columns" || k == "\u7d50\u69cb\u67f1" || k == "\u67f1";
        }

        // 方向是否不同（算旋轉錯誤）；門窗只差內外／左右翻轉時回傳 false，flipNote 寫哪裡相反（提醒用）
        private static bool OrientationDiffers(ElementSnapshot std, ElementSnapshot stu, out string flipNote)
        {
            flipNote = null;
            double tol = T.RotationDegrees;
            // 很短的牆（長度不到厚度的 2 倍，像一小塊牆墩）：畫的方向看不出差別，不算旋轉錯誤（長度、厚度不同照常算）
            if (IsStubWall(std) || IsStubWall(stu)) return false;
            if (!HasFlips(std) || !HasFlips(stu))
            {
                // 柱換了類型（例如標準 40 x 70、學生 70 x 40 轉 90 度擺）：只算類型錯誤，不另算旋轉
                if (IsColumnLike(std) && !SameTypeName(std.FamilyType, stu.FamilyType)) return false;
                return RotationDiff(std, stu) > tol;
            }
            // 門窗：開門方向（面向）和把手方向（左右）在世界座標的角度
            double facing = AngleDiff(std.Rotation + FlipAngle(std, FacingKey), stu.Rotation + FlipAngle(stu, FacingKey));
            double hand = AngleDiff(std.Rotation + FlipAngle(std, HandKey), stu.Rotation + FlipAngle(stu, HandKey));
            bool facingSame = facing <= tol, handSame = hand <= tol;
            bool facingOpposite = Math.Abs(facing - 180) <= tol, handOpposite = Math.Abs(hand - 180) <= tol;
            if (facingSame && handSame) return false;   // 外觀完全一樣（例如轉 180 度再內外、左右都翻轉）
            if ((facingSame || facingOpposite) && (handSame || handOpposite))
            {
                var parts = new List<string>();
                if (facingOpposite) parts.Add("\u5167\u5916\u76f8\u53cd");   // 內外相反
                if (handOpposite) parts.Add("\u5de6\u53f3\u76f8\u53cd");     // 左右相反
                flipNote = string.Join("\u3001", parts);
                return false;
            }
            return true;   // 轉了其他角度（例如 90 度）
        }

        // 線型構件（牆、梁、管線）方向相同（平行，容許 5°）；非線型構件不看方向
        private static bool SameDirection(ElementSnapshot a, ElementSnapshot b) =>
            !(a.IsLinear && b.IsLinear) || RotationDiff(a, b) <= 5.0;

        // pass 0：同類型且同方向；pass 1：同類型；pass 2：不限類型、同方向；pass 3：不限類型
        // preferHostId：依附構件優先選「主體是這個學生元件」的候選（0 = 不指定）
        private int FindClosest(ElementSnapshot target, List<ElementSnapshot> candidates, HashSet<int> used, int pass,
            long preferHostId = 0)
        {
            bool sameTypeOnly = pass <= 1;
            int bestIdx = -1;
            double bestDist = double.MaxValue;
            bool bestHostMatch = false;
            string key = KeyOf(target);
            // 手畫的內建族群不管歸在哪個類別（例如牆），水平方向都用一般模型的容許誤差；
            // 高度照類別（樓梯平台這類內建樓板會隨扶手、樓梯重新生成小幅上下移動）
            double zTolerance = GetTolerance(key);
            double tolerance = HasShape(target) ? T.InPlace : zTolerance;

            for (int i = 0; i < candidates.Count; i++)
            {
                if (used.Contains(i)) continue;
                if (KeyOf(candidates[i]) != key) continue;
                if (sameTypeOnly && !SameType(target, candidates[i])) continue;
                if ((pass == 0 || pass == 2) && !SameDirection(target, candidates[i])) continue;


                var c = candidates[i];
                double zDist = Math.Abs(c.Z - target.Z);
                if (zDist > zTolerance) continue;

                double dist;
                if (TryAxis(target, out double ux, out double uy, out double len))
                {
                    // 線型構件（梁、牆）：沿著自身方向的偏移只是長度變了（例如柱變大、梁端退縮到柱面），
                    // 不算位置錯誤；只有「側向」偏移超過容許誤差才算
                    double dx = c.X - target.X, dy = c.Y - target.Y;
                    double along = Math.Abs(dx * ux + dy * uy);
                    double perp = Math.Abs(dx * uy - dy * ux);
                    if (perp > tolerance) continue;
                    if (along > Math.Max(tolerance, Math.Min(ALONG_TOLERANCE, 0.4 * len))) continue;
                    dist = Math.Sqrt(perp * perp + zDist * zDist) + 0.1 * along;
                }
                else
                {
                    double xyDist = Math.Sqrt(Math.Pow(c.X - target.X, 2) + Math.Pow(c.Y - target.Y, 2));
                    if (xyDist > tolerance) continue;
                    dist = Math.Sqrt(xyDist * xyDist + zDist * zDist);
                }
                bool hostMatch = preferHostId != 0 && c.HostId == preferHostId;
                if ((hostMatch && !bestHostMatch) || (hostMatch == bestHostMatch && dist < bestDist))
                {
                    bestDist = dist;
                    bestIdx = i;
                    bestHostMatch = hostMatch;
                }
            }


            return bestIdx;
        }

        // 手畫的內建族群（有記錄外框和體積）：配對到的兩個構件外形不同 → 「形狀畫錯」1 個錯誤。
        // 外形一改，外框中心就會跟著移動，那只是形狀改變的結果，不另算位置偏移；
        // 只有兩個外框完全沒有重疊時，才在說明裡補上「位置也不同」
        private CompareError ShapeChange(CompareError missing, CompareError extra,
            Dictionary<long, ElementSnapshot> stdById, Dictionary<long, ElementSnapshot> stuById)
        {
            if (!stdById.TryGetValue(missing.StdElementId, out var std) ||
                !stuById.TryGetValue(extra.StuElementId, out var stu))
                return null;
            if (!HasShape(std) || !HasShape(stu)) return null;

            var msgs = CheckAttributes(std, stu, out var keys);
            if (!keys.Any(ShapeKeys.IsShapeKey)) return null;

            string detail = $"\u3010{missing.Category}\u3011\u5916\u5f62\u4e0d\u540c\uff1a" + string.Join("\uff1b", msgs);
            if (!ShapesOverlap(std, stu, missing, extra))
                detail += $"\uff1b\u4f4d\u7f6e\u4e5f\u4e0d\u540c\uff0c\u61c9\u5728 X={missing.X:F0}, Y={missing.Y:F0}\uff0c\u5b78\u751f\u653e\u5728 X={extra.X:F0}, Y={extra.Y:F0}";

            return new CompareError
            {
                Type = ErrorType.WrongAttr,
                Category = missing.Category,
                X = missing.X,
                Y = missing.Y,
                Z = missing.Z,
                StudentX = extra.X,
                StudentY = extra.Y,
                StudentZ = extra.Z,
                Level = missing.Level,
                StdElementId = missing.StdElementId,
                StuElementId = extra.StuElementId,
                RawStudentX = extra.RawStudentX,
                RawStudentY = extra.RawStudentY,
                RawStudentZ = extra.RawStudentZ,
                HostId = missing.HostId,
                CategoryKey = missing.CategoryKey,
                FamilyName = missing.FamilyName,
                FamilyType = missing.FamilyType,
                Group = missing.Group,
                Detail = detail,
                DiffKeys = keys
            };
        }

        private static bool HasShape(ElementSnapshot e) =>
            e.Nums != null && e.Nums.ContainsKey(ShapeKeys.Height);

        private static bool HasNum(ElementSnapshot e, string key) => e.Nums != null && e.Nums.ContainsKey(key);

        private static bool ShapedPair(CompareError missing, CompareError extra,
            Dictionary<long, ElementSnapshot> stdById, Dictionary<long, ElementSnapshot> stuById) =>
            stdById.TryGetValue(missing.StdElementId, out var a) && stuById.TryGetValue(extra.StuElementId, out var b) &&
            HasShape(a) && HasShape(b);

        // 名稱不用比對的構件：實際尺寸已經記錄下來，族群、類型名稱只是學生自己取的，
        // 例如牆類型「RC 牆 12cm」和「12CM」材質、厚度都一樣就算正確。
        //   牆、樓板：厚度；內建族群：外框和體積；門、窗：寬度和高度（另外都比材質）
        // 兩邊都有這些尺寸資料才忽略名稱，否則照舊比對名稱，避免尺寸錯了卻判定通過
        private static bool NameFree(ElementSnapshot std, ElementSnapshot stu)
        {
            if (HasShape(std) && HasShape(stu)) return true;
            string key = KeyOf(std);
            if (key != KeyOf(stu)) return false;
            if (key == "OST_Walls" || key == "OST_Floors")
                return HasNum(std, "\u539a\u5ea6") && HasNum(stu, "\u539a\u5ea6");
            if (key == "OST_Doors" || key == "OST_Windows")
                return HasNum(std, "\u5bec\u5ea6") && HasNum(stu, "\u5bec\u5ea6") &&
                       HasNum(std, "\u9ad8\u5ea6") && HasNum(stu, "\u9ad8\u5ea6");
            return false;
        }

        private static int errorKeyIndex(List<string> keys, string key) => keys.IndexOf(key);

        private static string MaterialText(string m) => string.IsNullOrEmpty(m) ? "\u672a\u6307\u5b9a" : m;

        // 內建族群轉了 90 度（或 270 度）：外框長寬互換是旋轉造成的，比對外形時要對調
        private static bool QuarterTurn(ElementSnapshot a, ElementSnapshot b) =>
            HasShape(a) && HasShape(b) && Math.Abs(RotationDiff(a, b) - 90.0) < 5.0;

        private static string ShapeKey(string key, bool swapLW) =>
            !swapLW ? key : key == ShapeKeys.Length ? ShapeKeys.Width : key == ShapeKeys.Width ? ShapeKeys.Length : key;

        // 兩個內建族群外框和體積都相同（誤差內；轉 90 度時長寬對調比）
        private static bool SameShape(ElementSnapshot a, ElementSnapshot b)
        {
            bool swap = QuarterTurn(a, b);
            foreach (var k in new[] { ShapeKeys.Length, ShapeKeys.Width, ShapeKeys.Height, ShapeKeys.Volume })
            {
                if (!a.Nums.TryGetValue(k, out double va) || !b.Nums.TryGetValue(ShapeKey(k, swap), out double vb)) continue;
                if (Math.Abs(va - vb) > NumTolerance(k, va)) return false;
            }
            return true;
        }

        // 同一種材質：名稱相同，或名稱不同但類別、顏色、透明度、密度都相同（學生只是把材質改名）
        // 材質：名稱相同，或屬性相同（名稱、類別不同不算：英文版 Revit 的「Brick, Common, Red／Masonry」
        // 和中文版的「磚、一般、紅色／磚石」是同一種材質，顏色、透明度、密度相同就算一樣）
        // 另外：英文版樣板的預設材質（Default Wall、Default Floor…）等於沒指定；
        // 中英文版的同一種材質（「Concrete」＝「混凝土 - 現場澆注混凝土」、「Glass」＝「玻璃」）類別相同、密度相同就算一樣（預設顏色不同）
        private static bool SameMaterial(ElementSnapshot std, ElementSnapshot stu) =>
            (std.Material ?? "") == (stu.Material ?? "") ||
            (IsDefaultMaterial(std.Material) && IsDefaultMaterial(stu.Material)) ||
            SameMaterialAcrossLanguages(std, stu) ||
            (!string.IsNullOrEmpty(std.MaterialSig) && std.MaterialSig == stu.MaterialSig) ||
            (!string.IsNullOrEmpty(std.MaterialSig) && !string.IsNullOrEmpty(stu.MaterialSig) &&
             SigWithoutClass(std.MaterialSig) == SigWithoutClass(stu.MaterialSig));

        private static bool IsDefaultMaterial(string m)
        {
            string t = (m ?? "").Trim().ToLowerInvariant();
            return t.Length == 0 || t.StartsWith("default") || t.Contains("\u9810\u8a2d") || t == "<by category>" || t.Contains("\u4f9d\u54c1\u985e");
        }

        private static bool HasCjk(string s) => !string.IsNullOrEmpty(s) && s.Any(ch => ch >= '\u4e00' && ch <= '\u9fff');

        private static bool SameMaterialAcrossLanguages(ElementSnapshot std, ElementSnapshot stu)
        {
            if (HasCjk(std.Material) == HasCjk(stu.Material)) return false;
            if (string.IsNullOrEmpty(std.MaterialSig) || string.IsNullOrEmpty(stu.MaterialSig) ||
                std.MaterialSig.Contains(";") || stu.MaterialSig.Contains(";")) return false;
            var a = std.MaterialSig.Split('|');
            var b = stu.MaterialSig.Split('|');
            if (a.Length != 4 || b.Length != 4) return false;
            if (TranslateWords(a[0]).Trim() != TranslateWords(b[0]).Trim()) return false;
            double da, db;
            bool na = double.TryParse(a[3], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out da);
            bool nb = double.TryParse(b[3], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out db);
            if (na != nb) return false;
            return !na || Math.Abs(da - db) <= Math.Max(1.0, 0.01 * Math.Abs(da));
        }

        // 材質屬性「類別|R,G,B|透明度|密度」去掉類別（類別名稱會隨 Revit 介面語言不同）
        private static string SigWithoutClass(string sig) =>
            string.Join("; ", sig.Split(';').Select(seg =>
            {
                var p = seg.Trim().Split('|');
                return p.Length == 4 ? p[1] + "|" + p[2] + "|" + p[3] : seg.Trim();
            }));

        // 材質不同時說明是哪一項屬性不同（兩邊都只有一個材質、且都有屬性資料時）
        private static string MaterialDiffNote(ElementSnapshot std, ElementSnapshot stu)
        {
            if (string.IsNullOrEmpty(std.MaterialSig) || string.IsNullOrEmpty(stu.MaterialSig) ||
                std.MaterialSig.Contains(";") || stu.MaterialSig.Contains(";"))
                return "";
            string[] a = std.MaterialSig.Split('|'), b = stu.MaterialSig.Split('|');
            if (a.Length != 4 || b.Length != 4) return "";
            string[] labels = { "\u985e\u5225", "\u984f\u8272", "\u900f\u660e\u5ea6", "\u5bc6\u5ea6" };
            var diff = new List<string>();
            for (int i = 0; i < 4; i++)
                if (a[i] != b[i]) diff.Add(labels[i]);
            return diff.Count == 0 ? "" : "\uff08" + string.Join("\u3001", diff) + "\u4e0d\u540c\uff09";
        }

        // 兩個外框是否重疊（座標已做整棟偏移校正）
        private static bool ShapesOverlap(ElementSnapshot std, ElementSnapshot stu, CompareError missing, CompareError extra)
        {
            double N(ElementSnapshot e, string k) => e.Nums.TryGetValue(k, out var v) ? v : 0;
            return Math.Abs(extra.X - missing.X) < (N(std, ShapeKeys.Length) + N(stu, ShapeKeys.Length)) / 2 &&
                   Math.Abs(extra.Y - missing.Y) < (N(std, ShapeKeys.Width) + N(stu, ShapeKeys.Width)) / 2 &&
                   Math.Abs(extra.Z - missing.Z) < (N(std, ShapeKeys.Height) + N(stu, ShapeKeys.Height)) / 2;
        }

        // 比對屬性，回傳每一項差異的說明；keys 是不同的項目名稱（用來判斷是不是「改了類型內容」）
        private List<string> CheckAttributes(ElementSnapshot std, ElementSnapshot stu, out List<string> keys)
        {
            double magnitude;
            return CheckAttributes(std, stu, out keys, out magnitude);
        }

        // magnitude：只有數值（高度、厚度、級高…）不同時，差最多的那一項（mm）；有類型、材質等其他差異時是 NaN
        private List<string> CheckAttributes(ElementSnapshot std, ElementSnapshot stu, out List<string> keys, out double magnitude)
        {
            var errors = new List<string>();
            var k = new List<string>();
            keys = k;
            double maxDiff = 0;
            bool measurable = true;

            void Diff(string key, string message) { k.Add(key); errors.Add(message); }
            void NonNum(string key, string message) { measurable = false; Diff(key, message); }

            // 尺寸資料齊全的構件不比名稱，改成材質一定要相同（標準沒指定材質、學生指定了也算不同）
            bool nameFree = NameFree(std, stu);

            if (!nameFree && !string.IsNullOrEmpty(std.FamilyName) && !string.IsNullOrEmpty(stu.FamilyName) &&
                !SameFamilyName(std.FamilyName, stu.FamilyName))
                NonNum("\u65cf\u7fa4", $"\u65cf\u7fa4\u61c9\u70ba\u300c{std.FamilyName}\u300d\uff0c\u5b78\u751f\u7528\u7684\u662f\u300c{stu.FamilyName}\u300d");

            if (!nameFree && !SameSize(std, stu) && !string.IsNullOrEmpty(std.FamilyType) && !SameTypeName(std.FamilyType, stu.FamilyType, AnyOrderDims(std)))
                NonNum("\u985e\u578b", $"\u65cf\u7fa4\u985e\u578b\u61c9\u70ba\u300c{std.FamilyType}\u300d\uff0c\u5b78\u751f\u586b\u7684\u662f\u300c{stu.FamilyType}\u300d");

            // 材質：名稱不同但屬性相同算同一種（改名）；尺寸資料齊全的構件標準沒指定、學生指定了也算不同
            bool materialDiff = (nameFree || !string.IsNullOrEmpty(std.Material)) && !SameMaterial(std, stu);
            if (materialDiff)
                NonNum("\u6750\u8cea", $"\u6750\u8cea\u61c9\u70ba\u300c{MaterialText(std.Material)}\u300d\uff0c\u5b78\u751f\u586b\u7684\u662f\u300c{MaterialText(stu.Material)}\u300d" + MaterialDiffNote(std, stu));

            // 參數（樓梯級高、級深、階數、牆高、扶手高度…）：兩邊都有的才比
            if (std.Nums != null && stu.Nums != null)
            {
                bool swapLW = QuarterTurn(std, stu);   // 只算旋轉錯誤，不另算外形不同
                foreach (var kv in std.Nums)
                {
                    if (!stu.Nums.TryGetValue(ShapeKey(kv.Key, swapLW), out double v)) continue;
                    if (Math.Abs(v - kv.Value) > NumTolerance(kv.Key, kv.Value))
                    {
                        if (IsCount(kv.Key) || kv.Key == ShapeKeys.Volume) measurable = false;
                        else maxDiff = Math.Max(maxDiff, Math.Abs(v - kv.Value));
                        Diff(kv.Key, $"{kv.Key}\u61c9\u70ba {FormatNum(kv.Key, kv.Value)}\uff0c\u5b78\u751f\u7684\u662f {FormatNum(kv.Key, v)}");
                    }
                }

                // 內建族群轉了 90 度（Revit 沒有記錄內建族群的旋轉角）：外框長、寬剛好對調。
                // 兩句「外框長應為…」「外框寬應為…」合成一句「方向轉了 90 度」，比較好懂（仍算 1 個屬性錯誤）
                int iL = errorKeyIndex(k, ShapeKeys.Length), iW = errorKeyIndex(k, ShapeKeys.Width);
                if (!swapLW && iL >= 0 && iW >= 0 &&
                    std.Nums.TryGetValue(ShapeKeys.Length, out double sL) && std.Nums.TryGetValue(ShapeKeys.Width, out double sW) &&
                    stu.Nums.TryGetValue(ShapeKeys.Length, out double uL) && stu.Nums.TryGetValue(ShapeKeys.Width, out double uW) &&
                    Math.Abs(sL - uW) <= NumTolerance(ShapeKeys.Length, sL) && Math.Abs(sW - uL) <= NumTolerance(ShapeKeys.Width, sW))
                {
                    measurable = false;   // 轉了 90 度，不是尺寸差
                    int first = Math.Min(iL, iW), second = Math.Max(iL, iW);
                    errors[first] = $"\u65b9\u5411\u8f49\u4e86 90 \u5ea6\uff08\u5916\u6846\u9577\u5bec\u4e92\u63db\uff1a\u61c9\u70ba {sL:F0} \u00d7 {sW:F0} mm\uff0c\u5b78\u751f\u7684\u662f {uL:F0} \u00d7 {uW:F0} mm\uff09";
                    errors.RemoveAt(second);
                    k.RemoveAt(second);
                }
            }
            if (std.Texts != null && stu.Texts != null)
            {
                foreach (var kv in std.Texts)
                {
                    if (kv.Key == FacingKey || kv.Key == HandKey) continue;   // 門窗翻轉看開門方向（OrientationDiffers），只提醒
                    if (!stu.Texts.TryGetValue(kv.Key, out string v)) continue;
                    if (v != kv.Value)
                        NonNum(kv.Key, $"{kv.Key}\u61c9\u70ba\u300c{kv.Value}\u300d\uff0c\u5b78\u751f\u7684\u662f\u300c{v}\u300d");
                }
            }

            magnitude = errors.Count > 0 && measurable ? maxDiff : double.NaN;
            return errors;
        }

        // 個數類（階數、梯段數、平台數）沒有單位、要完全相同
        private static bool IsCount(string key) => key.EndsWith("\u6578");

        // 參數容許誤差（mm）
        private static double NumTolerance(string key, double stdValue = 0)
        {
            // 內建族群外形：體積差 0.5% 以上（至少 0.001 m3）、外框差 10mm 以上才算畫錯（預設值，可在容差設定修改）
            if (key == ShapeKeys.Volume) return Math.Max(0.001, Math.Abs(stdValue) * T.VolumePercent / 100.0);
            if (ShapeKeys.IsShapeKey(key)) return T.Shape;
            if (SizeKeys.Contains(key)) return Math.Max(T.Shape, 15.0);   // 外觀大小
            if (IsCount(key)) return 0.5;
            if (key == "\u7d1a\u9ad8" || key == "\u7d1a\u6df1" || key == "\u6700\u5927\u7d1a\u9ad8" || key == "\u6700\u5c0f\u7d1a\u6df1") return T.StairStep;
            if (key.Contains("\u5bec\u5ea6") || key.Contains("\u539a\u5ea6") || key.Contains("\u504f\u79fb")) return T.WidthThickness;
            if (key.Contains("\u9ad8")) return T.Height;   // 牆高、扶手高度
            return T.Other;
        }

        private static string FormatNum(string key, double v)
        {
            if (IsCount(key)) return $"{v:F0}";
            if (key == ShapeKeys.Volume) return $"{v:F3} m\u00b3";
            return Math.Abs(v - Math.Round(v)) < 0.05 ? $"{v:F0} mm" : $"{v:F1} mm";
        }
    }
}