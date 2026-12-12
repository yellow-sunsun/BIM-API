using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using System;
using System.Collections.Generic;
using System.Linq;

namespace RevitGradingTool
{
    public class HighlightManager
    {
        private const double MM = 1.0 / 304.8;
        // 放大錯誤時的剖面框（以錯誤為中心，跟著鏡頭方向旋轉）
        private const double FOCUS_SIDE = 4000 * MM;      // 左右各 4m
        private const double FOCUS_BACK = 4000 * MM;      // 錯誤後方（建築內側）4m
        private const double FOCUS_FRONT = 1000 * MM;     // 錯誤前方（鏡頭那側）只留 1m，避免外牆擋住
        private const double FOCUS_BELOW = 2500 * MM;     // 錯誤下方 2.5m
        private const double CAMERA_PITCH_DEG = 35;       // 鏡頭往下俯視的角度
        // 大型構件（繞屋頂一圈的造型牆、樓梯、樓板…）：剖面框水平方向放大到整個構件都看得到
        // （上下維持原本的切法：上方切掉才看得到構件，柱子放大到整根會被上層樓板蓋住）
        private const double FOCUS_MARGIN = 500 * MM;       // 構件外圍多留 0.5m
        private const double FOCUS_FRONT_MARGIN = 100 * MM; // 鏡頭那側只多留 0.1m，避免把外牆包進來擋住
        private const double FOCUS_MAX_HALF = 30000 * MM;   // 最多放大到錯誤四周 30m

        private readonly Document _doc;
        private readonly View _view;   // 標色所在的視圖（3D 視圖）
        private readonly List<ElementId> _highlightedIds = new List<ElementId>();
        private readonly List<ElementId> _markerIds = new List<ElementId>();
        // 每個錯誤在這個模型中對應的元件（標色的構件或標記方塊），放大時用來選取
        private readonly Dictionary<CompareError, ElementId> _errorElements = new Dictionary<CompareError, ElementId>();

        // 原本的剖面框與視角，清除時還原
        private bool _sectionBoxSaved;
        private bool _origSectionBoxActive;
        private BoundingBoxXYZ _origSectionBox;
        private ViewOrientation3D _origOrientation;

        public HighlightManager(Document doc, View view)
        {
            _doc = doc;
            _view = view ?? doc.ActiveView;
        }

        // 標色顏色：紅＝缺少、綠＝多餘、黃＝位置偏移 / 旋轉錯誤、紫＝屬性錯誤
        // （不用藍色：Revit 選取構件時會顯示成藍色，放大到某個錯誤時會選取它，用藍色會分不清）
        // （構件本身不透明；只在另一個模型有的構件，放同形狀的半透明標記）
        private static readonly Color MissingColor = new Color(255, 0, 0);
        private static readonly Color ExtraColor = new Color(0, 176, 80);
        private static readonly Color MoveColor = new Color(255, 255, 0);
        private static readonly Color AttrColor = new Color(160, 32, 240);
        private const int MARKER_TRANSPARENCY = 70;   // 同形狀標記的透明度（0＝不透明、100＝全透明）

        public Document Doc => _doc;

        // 另一個模型（標準模型的另一個是學生模型，反之亦然）：缺少或多餘的構件從這裡讀取實際形狀
        public Document OtherDoc { get; set; }

        // 合併的錯誤（例如一起被移動的牆和門）：組裡每個構件都要標色
        private static IEnumerable<CompareError> WithRelated(List<CompareError> errors)
        {
            foreach (var err in errors)
            {
                yield return err;
                if (err.Related == null) continue;
                foreach (var r in err.Related) yield return r;
            }
        }


        // 找預設的 {3D} 視圖，沒有的話建立一個
        public static View3D Get3DView(Document doc)
        {
            var views = new FilteredElementCollector(doc).OfClass(typeof(View3D)).Cast<View3D>()
                .Where(v => !v.IsTemplate && !v.IsPerspective)
                .OrderBy(v => v.Name == "{3D}" ? 0 : v.Name.StartsWith("{3D") ? 1 : 2)
                .ThenBy(v => v.Name)
                .ToList();
            if (views.Count > 0) return views[0];

            var vft = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>()
                .FirstOrDefault(t => t.ViewFamily == ViewFamily.ThreeDimensional);
            if (vft == null) return null;
            using (var tx = new Transaction(doc, "\u5efa\u7acb 3D \u8996\u5716"))
            {
                tx.Start();
                var v = View3D.CreateIsometric(doc, vft.Id);
                tx.Commit();
                return v;
            }
        }

        public void ClearAll()
        {
            using (var tx = new Transaction(_doc, "\u6e05\u9664\u6a19\u8272"))
            {
                tx.Start();

                foreach (var id in _highlightedIds)
                {
                    if (_doc.GetElement(id) != null)
                        _view.SetElementOverrides(id, new OverrideGraphicSettings());
                }

                foreach (var id in _markerIds)
                {
                    if (_doc.GetElement(id) != null)
                        _doc.Delete(id);
                }

                if (_sectionBoxSaved && _view is View3D v3)
                {
                    if (_origSectionBox != null) v3.SetSectionBox(_origSectionBox);
                    v3.IsSectionBoxActive = _origSectionBoxActive;
                    if (_origOrientation != null && !v3.IsLocked) v3.SetOrientation(_origOrientation);
                    _sectionBoxSaved = false;
                }

                tx.Commit();
            }

            _highlightedIds.Clear();
            _markerIds.Clear();
            _errorElements.Clear();
        }

        // 只取消顏色與標記，不動剖面框和視角：重新標色、「並排檢視（不標色）」時畫面維持在原本的位置
        // （要連剖面框、視角一起還原請用 ClearAll）
        public void ClearColorsOnly()
        {
            using (var tx = new Transaction(_doc, "\u53d6\u6d88\u6a19\u8272"))
            {
                tx.Start();

                foreach (var id in _highlightedIds)
                {
                    if (_doc.GetElement(id) != null)
                        _view.SetElementOverrides(id, new OverrideGraphicSettings());
                }

                foreach (var id in _markerIds)
                {
                    if (_doc.GetElement(id) != null)
                        _doc.Delete(id);
                }

                tx.Commit();
            }

            _highlightedIds.Clear();
            _markerIds.Clear();
            _errorElements.Clear();
        }

        // 標準模型標色（用標準座標）
        public void Highlight(List<CompareError> errors, ModelSnapshot standard)
        {
            ClearColorsOnly();

            using (var tx = new Transaction(_doc, "\u6a19\u8272\u5b78\u751f\u932f\u8aa4"))
            {
                tx.Start();
                foreach (var err in WithRelated(errors))
                {
                    if (err.CategoryKey == LevelCheck.CategoryKey) continue;   // 樓層高程錯誤沒有構件可以標色
                    XYZ position = new XYZ(err.X * MM, err.Y * MM, err.Z * MM);
                    if (err.Type == ErrorType.Extra)
                        AddMarker(err, position, "\u2b06 \u591a\u9918\u69cb\u4ef6", ExtraColor, err.StuElementId,
                            new XYZ(err.X - err.RawStudentX, err.Y - err.RawStudentY, err.Z - err.RawStudentZ));
                    else
                        ApplyColor(err, position, err.StdElementId);
                }
                tx.Commit();
            }
        }

        // 學生模型標色（用學生模型的原始座標，避免整棟偏移時標錯位置）
        public void HighlightStudent(List<CompareError> errors)
        {
            ClearColorsOnly();

            using (var tx = new Transaction(_doc, "\u6a19\u8272\u5b78\u751f\u932f\u8aa4"))
            {
                tx.Start();
                foreach (var err in WithRelated(errors))
                {
                    if (err.CategoryKey == LevelCheck.CategoryKey) continue;   // 樓層高程錯誤沒有構件可以標色
                    XYZ position = new XYZ(err.RawStudentX * MM, err.RawStudentY * MM, err.RawStudentZ * MM);
                    if (err.Type == ErrorType.Missing)
                        AddMarker(err, position, "\u2b07 \u6b64\u8655\u7f3a\u5c11\u69cb\u4ef6", MissingColor, err.StdElementId,
                            new XYZ(err.RawStudentX - err.X, err.RawStudentY - err.Y, err.RawStudentZ - err.Z));
                    else
                        ApplyColor(err, position, err.StuElementId);
                }
                tx.Commit();
            }
        }

        // 剖面框頂部要切在錯誤上方多少：梁被上方樓板蓋住，要切得很低；樓板本身薄
        private static double TopCut(string category)
        {
            if (category == "\u7d50\u69cb\u69cb\u67b6") return 150 * MM;
            if (category == "\u6a13\u677f") return 600 * MM;
            return 1000 * MM;
        }

        // 放大到某個錯誤：
        // 1. 鏡頭從建築外側、往下俯視 35° 對準錯誤，錯誤位於畫面正中央
        // 2. 剖面框跟著鏡頭方向旋轉，鏡頭那一側和錯誤上方切得很近，外牆、上層樓板不會擋住
        // 3. 視窗放大到剖面框範圍，並選取該構件
        public void FocusOn(CompareError err, XYZ centerMm, XYZ buildingCenterMm, bool select)
        {
            var v3 = _view as View3D;
            XYZ c = new XYZ(centerMm.X * MM, centerMm.Y * MM, centerMm.Z * MM);

            // 「往外」方向：從建築中心指向錯誤（水平），鏡頭放在這一側往內看
            XYZ outward = new XYZ(c.X - buildingCenterMm.X * MM, c.Y - buildingCenterMm.Y * MM, 0);
            outward = outward.GetLength() < 1e-6 ? new XYZ(1, -1, 0).Normalize() : outward.Normalize();
            XYZ right = new XYZ(outward.Y, -outward.X, 0);   // right x outward = Z（右手座標）
            double top = TopCut(err.Category);

            // 剖面框範圍（以錯誤為原點：X＝往右、Y＝往外（鏡頭那側）、Z＝往上）
            double boxMinX = -FOCUS_SIDE, boxMaxX = FOCUS_SIDE;
            double boxMinY = -FOCUS_BACK, boxMaxY = FOCUS_FRONT;
            double boxMinZ = -FOCUS_BELOW, boxMaxZ = top;   // 上下不放大

            // 大型構件：錯誤的座標是構件外框的中心，可能根本不在構件上（例如繞屋頂一圈的造型牆，中心是屋頂中間的空地），
            // 或構件比預設範圍大、靠鏡頭那側被切掉。把剖面框水平方向放大到整個構件都在裡面
            BoundingBoxXYZ ext = FocusExtent(err);
            if (ext != null)
            {
                double lx0 = double.MaxValue, ly0 = double.MaxValue;
                double lx1 = double.MinValue, ly1 = double.MinValue;
                foreach (XYZ p in BoxCorners(ext))
                {
                    XYZ d = p - c;
                    double lx = d.DotProduct(right), ly = d.DotProduct(outward);
                    lx0 = Math.Min(lx0, lx); lx1 = Math.Max(lx1, lx);
                    ly0 = Math.Min(ly0, ly); ly1 = Math.Max(ly1, ly);
                }
                boxMinX = Math.Max(-FOCUS_MAX_HALF, Math.Min(boxMinX, lx0 - FOCUS_MARGIN));
                boxMaxX = Math.Min(FOCUS_MAX_HALF, Math.Max(boxMaxX, lx1 + FOCUS_MARGIN));
                boxMinY = Math.Max(-FOCUS_MAX_HALF, Math.Min(boxMinY, ly0 - FOCUS_MARGIN));
                boxMaxY = Math.Min(FOCUS_MAX_HALF, Math.Max(boxMaxY, ly1 + FOCUS_FRONT_MARGIN));
            }

            if (v3 != null)
            {
                using (var tx = new Transaction(_doc, "\u653e\u5927\u5230\u932f\u8aa4"))
                {
                    tx.Start();
                    if (!_sectionBoxSaved)
                    {
                        _origSectionBoxActive = v3.IsSectionBoxActive;
                        _origSectionBox = v3.GetSectionBox();
                        _origOrientation = v3.GetOrientation();
                        _sectionBoxSaved = true;
                    }

                    var t = Transform.Identity;
                    t.Origin = c;
                    t.BasisX = right;
                    t.BasisY = outward;
                    t.BasisZ = XYZ.BasisZ;
                    v3.SetSectionBox(new BoundingBoxXYZ
                    {
                        Transform = t,
                        Min = new XYZ(boxMinX, boxMinY, boxMinZ),
                        Max = new XYZ(boxMaxX, boxMaxY, boxMaxZ)
                    });
                    v3.IsSectionBoxActive = true;

                    if (!v3.IsLocked)
                    {
                        double pitch = CAMERA_PITCH_DEG * Math.PI / 180.0;
                        XYZ forward = new XYZ(-outward.X * Math.Cos(pitch), -outward.Y * Math.Cos(pitch), -Math.Sin(pitch)).Normalize();
                        XYZ up = (XYZ.BasisZ - forward * forward.DotProduct(XYZ.BasisZ)).Normalize();
                        XYZ eye = c - forward * (30000 * MM);
                        v3.SetOrientation(new ViewOrientation3D(eye, up, forward));
                    }
                    tx.Commit();
                }
            }

            var uiDoc = new UIDocument(_doc);
            var uiView = uiDoc.GetOpenUIViews().FirstOrDefault(u => u.ViewId == _view.Id);
            if (uiView != null)
            {
                // 以錯誤為中心、放大到剖面框大小（四周留一點邊）
                double r = Math.Max(Math.Max(-boxMinX, boxMaxX), Math.Max(-boxMinY, boxMaxY)) * 1.1;
                uiView.ZoomAndCenterRectangle(c - new XYZ(r, r, r), c + new XYZ(r, r, r));
            }

            if (select && _errorElements.TryGetValue(err, out ElementId id) && _doc.GetElement(id) != null)
                uiDoc.Selection.SetElementIds(new List<ElementId> { id });
        }

        // 放大時要整個框進來的範圍：這個錯誤在這個模型裡的構件（標色的構件或半透明標記）的外框。
        // 梁、牆這種線狀構件（有定位線）中心就在構件上，維持原本的範圍，回傳 null
        private BoundingBoxXYZ FocusExtent(CompareError err)
        {
            ElementId id;
            if (!_errorElements.TryGetValue(err, out id)) return null;
            Element el = _doc.GetElement(id);
            if (el == null) return null;

            // 標記是照另一個模型的構件做的：用那個構件判斷是不是線狀構件
            Element src = el;
            if (_markerIds.Contains(id))
            {
                long sid = err.Type == ErrorType.Missing ? err.StdElementId : err.StuElementId;
                src = (OtherDoc != null && OtherDoc.IsValidObject && sid != 0) ? OtherDoc.GetElement(new ElementId(sid)) : null;
            }
            if (src == null || src.Location is LocationCurve) return null;
            return el.get_BoundingBox(null);
        }

        private static IEnumerable<XYZ> BoxCorners(BoundingBoxXYZ bb)
        {
            Transform t = bb.Transform ?? Transform.Identity;
            for (int i = 0; i < 8; i++)
            {
                yield return t.OfPoint(new XYZ(
                    (i & 1) == 0 ? bb.Min.X : bb.Max.X,
                    (i & 2) == 0 ? bb.Min.Y : bb.Max.Y,
                    (i & 4) == 0 ? bb.Min.Z : bb.Max.Z));
            }
        }

        // 構件只在另一個模型裡有（學生缺少的、學生多畫的）：在這個模型放一個「長得跟那個構件一樣」的半透明標記。
        //   1. 從另一個模型讀出那個構件的實體，平移到這個模型對應的位置（shiftMm：兩個模型之間的偏移）
        //   2. 讀不到或 Revit 不接受那個形狀：用那個構件的外框（長寬高相同的方塊）
        //   3. 找不到那個構件：用 800mm 的方塊
        // 3D 視圖不能放文字註記；平面圖則放文字
        private void AddMarker(CompareError err, XYZ position, string label, Color color, long sourceId, XYZ shiftMm)
        {
            ElementId id;
            string how;
            if (_view is View3D)
            {
                Element src = (OtherDoc != null && OtherDoc.IsValidObject && sourceId != 0)
                    ? OtherDoc.GetElement(new ElementId(sourceId)) : null;
                var move = Transform.CreateTranslation(new XYZ(shiftMm.X * MM, shiftMm.Y * MM, shiftMm.Z * MM));

                DirectShape ds = null;
                how = "\u5be6\u969b\u5f62\u72c0";
                if (src != null)
                {
                    var solids = CollectSolids(src).Select(s => (GeometryObject)SolidUtils.CreateTransformed(s, move)).ToList();
                    if (solids.Count > 0) ds = TryCreateShape(solids);
                    if (ds == null)
                    {
                        how = "\u5916\u6846\u65b9\u584a";
                        var bb = src.get_BoundingBox(null);
                        if (bb != null)
                            ds = TryCreateShape(new List<GeometryObject> { BoxSolid(move.OfPoint(bb.Min), move.OfPoint(bb.Max)) });
                    }
                }
                if (ds == null)
                {
                    how = "\u9810\u8a2d\u65b9\u584a";
                    double half = 400 * MM;
                    ds = TryCreateShape(new List<GeometryObject>
                    {
                        BoxSolid(position - new XYZ(half, half, half), position + new XYZ(half, half, half))
                    });
                }

                ds.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.Set(label);
                id = ds.Id;
                // 標記是「這裡應該有 / 多了一個」的提示，要比實體淡很多才分得出來：填色 70% 透明，邊線維持原色
                _view.SetElementOverrides(id, ColorOverride(color, MARKER_TRANSPARENCY));
            }
            else
            {
                how = "\u6587\u5b57";
                var options = new TextNoteOptions
                {
                    HorizontalAlignment = HorizontalTextAlignment.Center,
                    TypeId = _doc.GetDefaultElementTypeId(ElementTypeGroup.TextNoteType)
                };
                id = TextNote.Create(_doc, _view.Id, position, label, options).Id;
            }
            _markerIds.Add(id);
            _errorElements[err] = id;
            HighlightEvent.Log($"  [{_doc.Title}] \u653e\u6a19\u8a18\uff08{how}\uff09{err.Type} {err.Category} {err.FamilyType} \u2192 \u5143\u4ef6 {id}");
        }

        // 建立標記用的 DirectShape；Revit 不接受這個形狀時回傳 null（不留下空的元件）
        private DirectShape TryCreateShape(IList<GeometryObject> shape)
        {
            DirectShape ds = null;
            try
            {
                ds = DirectShape.CreateElement(_doc, new ElementId(BuiltInCategory.OST_GenericModel));
                ds.SetShape(shape);
                return ds;
            }
            catch
            {
                if (ds != null && ds.IsValidObject) _doc.Delete(ds.Id);
                return null;
            }
        }

        // 構件的所有實體（族群的幾何包在 GeometryInstance 裡，一層層展開，取得模型座標的實體）
        private static List<Solid> CollectSolids(Element el)
        {
            var result = new List<Solid>();
            var geo = el.get_Geometry(new Options { ComputeReferences = false, DetailLevel = ViewDetailLevel.Fine });
            if (geo != null) Collect(geo, result);
            return result;
        }

        private static void Collect(GeometryElement geo, List<Solid> result)
        {
            foreach (GeometryObject obj in geo)
            {
                if (obj is Solid s && s.Volume > 1e-9 && s.Faces.Size > 0)
                    result.Add(s);
                else if (obj is GeometryInstance gi)
                {
                    var inner = gi.GetInstanceGeometry();
                    if (inner != null) Collect(inner, result);
                }
            }
        }

        // 兩個角點之間的方塊實體（太薄的方向至少 10mm）
        private static Solid BoxSolid(XYZ a, XYZ b)
        {
            double minLen = 10 * MM;
            XYZ min = new XYZ(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Min(a.Z, b.Z));
            XYZ max = new XYZ(Math.Max(Math.Max(a.X, b.X), min.X + minLen),
                              Math.Max(Math.Max(a.Y, b.Y), min.Y + minLen),
                              Math.Max(Math.Max(a.Z, b.Z), min.Z + minLen));
            var p0 = new XYZ(min.X, min.Y, min.Z);
            var p1 = new XYZ(max.X, min.Y, min.Z);
            var p2 = new XYZ(max.X, max.Y, min.Z);
            var p3 = new XYZ(min.X, max.Y, min.Z);
            var loop = new CurveLoop();
            loop.Append(Line.CreateBound(p0, p1));
            loop.Append(Line.CreateBound(p1, p2));
            loop.Append(Line.CreateBound(p2, p3));
            loop.Append(Line.CreateBound(p3, p0));
            return GeometryCreationUtilities.CreateExtrusionGeometry(new List<CurveLoop> { loop }, XYZ.BasisZ, max.Z - min.Z);
        }

        private void ApplyColor(CompareError err, XYZ position, long elementId)
        {
            // 優先用比對時記下的元件 Id；找不到時才用座標找最近的構件
            Element bestEl = elementId != 0 ? _doc.GetElement(new ElementId(elementId)) : null;
            if (bestEl == null || bestEl.Category?.Name != err.Category)
                bestEl = FindByPosition(err, position);
            if (bestEl == null)
            {
                HighlightEvent.Log($"  [{_doc.Title}] \u627e\u4e0d\u5230\u8981\u6a19\u8272\u7684\u5143\u4ef6\uff1a{err.Type} {err.Category} {err.FamilyType}\uff08Id {elementId}\uff09");
                return;
            }

            Color color = err.Type == ErrorType.Missing ? MissingColor
                        : err.Type == ErrorType.Extra ? ExtraColor
                        : err.Type == ErrorType.WrongRotation || err.Type == ErrorType.WrongPosition ? MoveColor
                        : AttrColor;
            _view.SetElementOverrides(bestEl.Id, ColorOverride(color, 0));
            _highlightedIds.Add(bestEl.Id);
            _errorElements[err] = bestEl.Id;
            HighlightEvent.Log($"  [{_doc.Title}] \u6a19\u8272 {err.Type} {err.Category} {err.FamilyType} \u2192 \u5143\u4ef6 {bestEl.Id}");
        }

        // 標色設定：表面和「切面」都上色（被剖面框切到的構件，從切面看也要有顏色），線條也同色
        private OverrideGraphicSettings ColorOverride(Color color, int transparency)
        {
            var ovr = new OverrideGraphicSettings();
            ElementId solid = GetSolidFillId();
            ovr.SetSurfaceForegroundPatternColor(color);
            ovr.SetSurfaceForegroundPatternId(solid);
            ovr.SetCutForegroundPatternColor(color);
            ovr.SetCutForegroundPatternId(solid);
            ovr.SetCutLineColor(color);
            ovr.SetProjectionLineColor(color);
            if (transparency > 0) ovr.SetSurfaceTransparency(transparency);
            return ovr;
        }

        private Element FindByPosition(CompareError err, XYZ position)
        {
            double tol = (err.Category == "\u6a13\u677f" || err.Category == "\u7246")
                ? 500.0 * MM : 50.0 * MM;

            Element bestEl = null;
            double bestDist = double.MaxValue;

            foreach (Element el in new FilteredElementCollector(_doc).WhereElementIsNotElementType())
            {
                if (el.Category?.Name != err.Category) continue;

                XYZ elPt = GetElementCenter(el);
                if (elPt == null) continue;

                double dist;
                if (err.Category == "\u7d50\u69cb\u67f1")
                {
                    double xyDist = Math.Sqrt(
                        Math.Pow(elPt.X - position.X, 2) +
                        Math.Pow(elPt.Y - position.Y, 2));
                    if (xyDist > tol) continue;
                    dist = Math.Abs(elPt.Z - position.Z);
                }
                else
                {
                    dist = elPt.DistanceTo(position);
                    if (dist > tol) continue;
                }

                if (dist < bestDist) { bestDist = dist; bestEl = el; }
            }
            return bestEl;
        }

        private XYZ GetElementCenter(Element el)
        {
            if (el.Category?.Name == "\u7d50\u69cb\u67f1")
            {
                BoundingBoxXYZ bb = el.get_BoundingBox(null);
                if (bb != null)
                {
                    if (el.Location is LocationPoint lp)
                        return new XYZ(lp.Point.X, lp.Point.Y, (bb.Min.Z + bb.Max.Z) / 2);
                }
            }

            if (el.Location is LocationPoint lp2) return lp2.Point;
            if (el.Location is LocationCurve lc)
                return (lc.Curve.GetEndPoint(0) + lc.Curve.GetEndPoint(1)) / 2;

            var geoOpt = new Options { ComputeReferences = false };
            var geoElem = el.get_Geometry(geoOpt);
            if (geoElem != null)
            {
                double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
                double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
                bool hasGeo = false;

                foreach (GeometryObject geoObj in geoElem)
                {
                    Solid solid = geoObj as Solid;
                    if (solid == null || solid.Volume <= 0) continue;
                    foreach (Edge edge in solid.Edges)
                    {
                        XYZ pt = edge.AsCurve().GetEndPoint(0);
                        minX = Math.Min(minX, pt.X); maxX = Math.Max(maxX, pt.X);
                        minY = Math.Min(minY, pt.Y); maxY = Math.Max(maxY, pt.Y);
                        minZ = Math.Min(minZ, pt.Z); maxZ = Math.Max(maxZ, pt.Z);
                        hasGeo = true;
                    }
                }

                if (hasGeo)
                    return new XYZ((minX + maxX) / 2, (minY + maxY) / 2, (minZ + maxZ) / 2);
            }

            return null;
        }

        private ElementId _solidFillId;

        private ElementId GetSolidFillId()
        {
            if (_solidFillId != null) return _solidFillId;
            foreach (FillPatternElement fp in new FilteredElementCollector(_doc).OfClass(typeof(FillPatternElement)))
            {
                if (fp.GetFillPattern().IsSolidFill)
                    return _solidFillId = fp.Id;
            }
            return _solidFillId = ElementId.InvalidElementId;
        }
    }
}