# -*- coding: utf-8 -*-
"""
批次產生錯誤模型（pyRevit / IronPython 2.7）

從一個完整的「標準模型」.rvt 出發，每個變體只改一個地方（或幾個），
另存成獨立的 .rvt，並輸出一份「答案表」CSV，記錄每個檔案改了哪個構件、
預期批改工具應該抓到什麼錯誤。

改動的類別：結構柱、結構構架（梁）、牆、樓板、門、窗，
以及衛浴設備、家具、燈具、櫥櫃、欄杆扶手、一般模型、樓梯（級高、級深、階數、平台、扶手…）。
執行時會另外輸出「類別統計.csv」，列出標準模型有哪些類別、各錯誤種類可用的構件數。

選項「重建全部構件」：每個模型改完錯誤後，把所有構件複製到原位、再刪掉原本的，
UniqueId 全部換新，像學生自己從頭建的模型（抄襲檢查的「相同構件」不會再判成拿標準答案檔修改）。
錯誤的種子不變，所以重建版和不重建版的錯誤完全一樣，兩份一起匯入可以測試「共同錯誤」能不能抓到抄襲。
"""
from __future__ import print_function

import io
import math
import os
import random
import re
import shutil
import tempfile
import time
import traceback

from Autodesk.Revit.DB import (
    BasicFileInfo, BuiltInCategory, BuiltInParameter, Element, ElementId,
    CategoryType, CurveElement, Dimension, ElementTransformUtils, FailureProcessingResult,
    FailureResolutionType, FailureSeverity, FamilyInstance, FilteredElementCollector,
    HostObjAttributes, IFailuresPreprocessor, TransactionStatus,
    Level, Line, LocationCurve, LocationPoint, ModelPathUtils, OpenOptions,
    SubTransaction,
    DetachFromCentralOption, SaveAsOptions, Transaction, Wall, WallKind,
    WorksharingSaveAsOptions, XYZ,
)
from Autodesk.Revit.DB import DirectShape, HostObject, MEPCurve, Mullion, Opening, Panel, Plane
from Autodesk.Revit.DB import Color, Family, JoinGeometryUtils, Material, StorageType
from Autodesk.Revit.DB import BoundingBoxIntersectsFilter, InstanceVoidCutUtils, Outline, SolidSolidCutUtils


from Autodesk.Revit.DB.Architecture import Railing, RailingType, Stairs, StairsLandingType, StairsType


from System.Collections.Generic import List

from pyrevit import forms, script

app = __revit__.Application  # noqa: F821  (pyRevit 內建變數)
output = script.get_output()

MM = 1.0 / 304.8          # mm -> Revit 內部單位（英尺）
SEED = 20261124           # 固定亂數種子：同一個模型每次產生的結果都一樣

CAT_COL = BuiltInCategory.OST_StructuralColumns
CAT_BEAM = BuiltInCategory.OST_StructuralFraming
CAT_WALL = BuiltInCategory.OST_Walls
CAT_FLOOR = BuiltInCategory.OST_Floors
CAT_DOOR = BuiltInCategory.OST_Doors
CAT_WIN = BuiltInCategory.OST_Windows
ALL_CATS = [CAT_COL, CAT_BEAM, CAT_WALL, CAT_FLOOR, CAT_DOOR, CAT_WIN]


# ---------------------------------------------------------------------------
# 工具函式
# ---------------------------------------------------------------------------

class SkipVariant(Exception):
    """模型裡找不到可以改的構件時跳過這個變體。"""
    pass


# Revit 錯誤可接受的自動處理方式：只會解開接合 / 約束，不會刪除或移動其他構件，
# 確保「每個模型只錯一點」不被破壞（刻意不包含 DeleteElements、MoveElements）
SAFE_RESOLUTIONS = [getattr(FailureResolutionType, n) for n in
                    ("UnlockConstraints", "DetachElements", "SkipElements", "FixElements")
                    if hasattr(FailureResolutionType, n)]


class SwallowWarnings(IFailuresPreprocessor):
    """批次執行時不要跳出視窗：
    - 警告（例如「構件重疊」）直接略過
    - 錯誤若有安全的處理方式（解除約束、分離接合）就自動處理
    - 其他錯誤整筆回復，並記下錯誤訊息給使用者看"""

    def __init__(self):
        self.errors = []      # Revit 的錯誤訊息
        self.resolved = []    # 自動處理過的錯誤
        self.rounds = 0

    def PreprocessFailures(self, accessor):
        resolved_any = False
        for f in accessor.GetFailureMessages():
            if f.GetSeverity() == FailureSeverity.Warning:
                accessor.DeleteWarning(f)
                continue
            text = f.GetDescriptionText()
            rtype = next((t for t in SAFE_RESOLUTIONS if f.HasResolutionOfType(t)), None)
            if rtype is None or self.rounds >= 3:
                self.errors.append(text)
                return FailureProcessingResult.ProceedWithRollBack
            f.SetCurrentResolutionType(rtype)
            accessor.ResolveFailure(f)
            self.resolved.append(u"%s → %s" % (text, rtype))
            resolved_any = True
        if resolved_any:
            self.rounds += 1
            return FailureProcessingResult.ProceedWithCommit
        return FailureProcessingResult.Continue


def elem_name(e):
    """取得元素名稱。IronPython 在 FamilySymbol 等類型上直接用 .Name 會出現
    AttributeError: Name，所以改從 Element 基底類別讀，再不行就讀類型名稱參數。"""
    if e is None:
        return u""
    try:
        return e.Name
    except AttributeError:
        pass
    try:
        return Element.Name.__get__(e)
    except Exception:
        pass
    p = e.get_Parameter(BuiltInParameter.SYMBOL_NAME_PARAM) or \
        e.get_Parameter(BuiltInParameter.ALL_MODEL_TYPE_NAME)
    return p.AsString() if p is not None and p.HasValue else u""


def eid(el):
    i = el.Id
    return i.Value if hasattr(i, "Value") else i.IntegerValue


def level_name(doc, el):
    lid = getattr(el, "LevelId", None)
    if lid is None or lid == ElementId.InvalidElementId:
        for bip in (BuiltInParameter.INSTANCE_REFERENCE_LEVEL_PARAM,
                    BuiltInParameter.FAMILY_LEVEL_PARAM,
                    BuiltInParameter.WALL_BASE_CONSTRAINT,
                    BuiltInParameter.LEVEL_PARAM,
                    BuiltInParameter.STAIRS_BASE_LEVEL_PARAM):
            p = el.get_Parameter(bip)
            if p is not None and p.HasValue:
                lid = p.AsElementId()
                break
    lv = doc.GetElement(lid) if lid is not None else None
    return elem_name(lv)


def is_in_place(el):
    if not isinstance(el, FamilyInstance):
        return False
    try:
        return el.Symbol.Family.IsInPlace
    except Exception:
        return False


def location_mm(el):
    loc = el.Location
    if is_in_place(el):
        # 內建族群的定位點固定在專案原點，跟實際位置無關，改用外框中心
        bb = el.get_BoundingBox(None)
        if bb is not None:
            p = (bb.Min + bb.Max) / 2.0
            return (p.X / MM, p.Y / MM, p.Z / MM)
    if isinstance(loc, LocationPoint):
        p = loc.Point
    elif isinstance(loc, LocationCurve):
        c = loc.Curve
        p = (c.GetEndPoint(0) + c.GetEndPoint(1)) / 2.0
    else:
        bb = el.get_BoundingBox(None)
        if bb is None:
            return (0.0, 0.0, 0.0)
        p = (bb.Min + bb.Max) / 2.0
    return (p.X / MM, p.Y / MM, p.Z / MM)


def type_name(doc, el):
    t = doc.GetElement(el.GetTypeId())
    return elem_name(t)


def collect(doc, cat):
    """收集可修改的構件：不在群組內、沒有被釘選，依 Id 排序確保結果可重現。"""
    els = [e for e in FilteredElementCollector(doc).OfCategory(cat).WhereElementIsNotElementType()
           if e.GroupId == ElementId.InvalidElementId and not e.Pinned]
    els.sort(key=eid)
    return els


def is_vertical_column(el):
    return isinstance(el, FamilyInstance) and isinstance(el.Location, LocationPoint)


def is_square_column(el):
    """正方形柱（類型名稱例如「40 x 40cm」）：轉 90 度外形完全一樣，批改工具不算旋轉錯誤，旋轉題不能選它。"""
    m = re.search(u"(\\d+(?:\\.\\d+)?)\\s*[xX\u00d7*]\\s*(\\d+(?:\\.\\d+)?)", family_text(el))
    return bool(m) and m.group(1) == m.group(2)


def is_line_beam(el):
    return isinstance(el.Location, LocationCurve) and isinstance(el.Location.Curve, Line)


def is_basic_line_wall(el):
    return (isinstance(el, Wall) and el.WallType.Kind == WallKind.Basic
            and isinstance(el.Location, LocationCurve) and isinstance(el.Location.Curve, Line))


def has_no_inserts(wall):
    return wall.FindInserts(True, True, True, True).Count == 0


def is_hosted_in_wall(el):
    return isinstance(el, FamilyInstance) and isinstance(el.Host, Wall)


def family_text(el):
    """族群名稱 + 類型名稱（小寫），用來辨認馬桶、洗手台等。"""
    try:
        sym = el.Symbol
        return (u"%s %s" % (sym.Family.Name, elem_name(sym))).lower()
    except Exception:
        return u""


def name_matches(*words):
    def ok(e):
        t = family_text(e)
        return isinstance(e, FamilyInstance) and any(w in t for w in words)
    return ok


def is_free_instance(e):
    """不依附在牆 / 樓板上的族群（可以自由旋轉、移動）。"""
    return isinstance(e, FamilyInstance) and (e.Host is None or isinstance(e.Host, Level))


def is_family_instance(e):
    """一般的可載入族群；排除內建族群，以及巢狀在別的族群裡的子元件（不能單獨刪除或移動）。"""
    return (isinstance(e, FamilyInstance) and not is_in_place(e)
            and getattr(e, "SuperComponent", None) is None)


def is_stairs(e):
    return isinstance(e, Stairs)


def stair_railings(doc, st):
    """樓梯的扶手，判斷方式跟批改工具相同：
    扶手有記錄主體（HostId）就看主體；沒有記錄的，歸給「中心距離最近、而且在 3m 內」的那座樓梯。
    （之前用外框重疊判斷，上下疊在一起的兩座樓梯會把別座的扶手也算進來）"""
    stairs = [s for s in FilteredElementCollector(doc).OfClass(Stairs)]

    def nearest_stair(r):
        best, best_d = None, None
        rc = center_xyz(r)
        for s in stairs:
            d = center_xyz(s).DistanceTo(rc) / MM
            if d < 3000 and (best is None or d < best_d):
                best, best_d = s, d
        return best

    found = {}
    for i in st.GetAssociatedRailings():
        found[eid(doc.GetElement(i))] = doc.GetElement(i)
    for r in FilteredElementCollector(doc).OfClass(Railing):
        if r.GroupId != ElementId.InvalidElementId or r.Pinned:
            continue
        if r.HostId == st.Id:
            found[eid(r)] = r
        elif r.HostId == ElementId.InvalidElementId:
            s = nearest_stair(r)
            if s is not None and s.Id == st.Id:
                found[eid(r)] = r
    return [found[k] for k in sorted(found)]


def is_free_railing(e):
    """不在樓梯上的欄杆（陽台、走廊欄杆等）。"""
    return isinstance(e, Railing) and e.HostId == ElementId.InvalidElementId


CAT_PLUMB = BuiltInCategory.OST_PlumbingFixtures
CAT_FURN = BuiltInCategory.OST_Furniture
CAT_LIGHT = BuiltInCategory.OST_LightingFixtures
CAT_CASE = BuiltInCategory.OST_Casework
CAT_RAIL = BuiltInCategory.OST_StairsRailing
CAT_STAIRS = BuiltInCategory.OST_Stairs
CAT_GENERIC = BuiltInCategory.OST_GenericModel
CAT_SPECIAL = BuiltInCategory.OST_SpecialityEquipment

TOILET_WORDS = (u"馬桶", u"便器", u"坐便", u"toilet", u"wc", u"water closet")
SINK_WORDS = (u"洗手", u"洗臉", u"面盆", u"臉盆", u"sink", u"lavatory", u"basin")
TUB_WORDS = (u"浴缸", u"bathtub", u"tub")


def is_toilet(e):
    """馬桶：名稱有馬桶相關字、而且不是洗手台（避免「馬桶＋洗手台組合」被當成兩種）。"""
    return name_matches(*TOILET_WORDS)(e) and not name_matches(*SINK_WORDS)(e)


def is_sink(e):
    return name_matches(*SINK_WORDS)(e) and not name_matches(*TOILET_WORDS)(e)

# 種類 → (類別清單, 篩選條件, 找不到時改用的種類)
CANDIDATES = {
    "col": ([CAT_COL], is_vertical_column, None),
    "col_rect": ([CAT_COL], lambda e: is_vertical_column(e) and not is_square_column(e), "col"),
    "beam": ([CAT_BEAM], is_line_beam, None),
    "wall": ([CAT_WALL], is_basic_line_wall, None),
    "wall_free": ([CAT_WALL], lambda e: is_basic_line_wall(e) and has_no_inserts(e), None),
    "floor": ([CAT_FLOOR], lambda e: True, None),
    "door": ([CAT_DOOR], is_hosted_in_wall, None),
    "win": ([CAT_WIN], is_hosted_in_wall, None),
    # 衛浴、家具等
    "plumb": ([CAT_PLUMB], is_family_instance, None),
    "plumb_free": ([CAT_PLUMB], lambda e: is_family_instance(e) and is_free_instance(e), None),
    "toilet": ([CAT_PLUMB], lambda e: is_toilet(e), "plumb"),
    "toilet_free": ([CAT_PLUMB], lambda e: is_toilet(e) and is_free_instance(e), "plumb_free"),
    "sink": ([CAT_PLUMB], lambda e: is_sink(e), "plumb"),
    "tub": ([CAT_PLUMB], name_matches(*TUB_WORDS), "plumb"),
    # 模型沒有家具時，改用特製設備 / 一般模型（同樣是獨立擺放的元件）
    "furniture": ([CAT_FURN], lambda e: is_family_instance(e) and is_free_instance(e), "equip_free"),
    "equip_free": ([CAT_SPECIAL, CAT_GENERIC], lambda e: is_family_instance(e) and is_free_instance(e), None),
    # 模型沒有燈具時，改用機電構件（電氣、機械設備、管線、風管）
    "light": ([CAT_LIGHT], is_family_instance, "mep"),
    "mep": ([BuiltInCategory.OST_ElectricalFixtures, BuiltInCategory.OST_ElectricalEquipment,
             BuiltInCategory.OST_MechanicalEquipment, BuiltInCategory.OST_PipeCurves,
             BuiltInCategory.OST_DuctCurves], lambda e: getattr(e, "SuperComponent", None) is None, None),
    "casework": ([CAT_CASE], is_family_instance, "casework_parent"),
    # 櫥櫃都是巢狀在別的族群裡時（例如整組廚具）：刪掉包含它的整個族群
    "casework_parent": ([CAT_CASE], lambda e: False, None),
    "generic": ([CAT_GENERIC, CAT_SPECIAL], lambda e: isinstance(e, FamilyInstance), None),
    "railing_free": ([CAT_RAIL], is_free_railing, "railing"),
    "railing": ([CAT_RAIL], lambda e: isinstance(e, Railing), None),
    # 樓梯
    "stairs": ([CAT_STAIRS], is_stairs, None),
    "stairs_runs": ([CAT_STAIRS], lambda e: is_stairs(e) and e.GetStairsRuns().Count > 0, None),
    "stairs_landing": ([CAT_STAIRS], lambda e: is_stairs(e) and e.GetStairsLandings().Count > 0, None),
    "stairs_rail": ([CAT_STAIRS], lambda e: is_stairs(e) and len(stair_railings(e.Document, e)) > 0, None),
    "stairs_rail2": ([CAT_STAIRS], lambda e: is_stairs(e) and len(stair_railings(e.Document, e)) >= 2, "stairs_rail"),
    "stair_railing": ([CAT_RAIL], lambda e: isinstance(e, Railing) and e.HostId != ElementId.InvalidElementId, "railing"),
    # 手畫的造型牆（內建族群，可能歸在一般模型或牆）：優先挑名稱有 GRC 的
    "grc": ([CAT_GENERIC, CAT_WALL, CAT_SPECIAL], lambda e: is_in_place(e) and u"grc" in family_text(e), "inplace"),
    "inplace": ([CAT_GENERIC, CAT_WALL, CAT_SPECIAL], is_in_place, None),
    # 沒有和其他構件「接合幾何」的：旋轉、上下移動時才不會連帶改變旁邊構件被切掉的外形
    "grc_free": ([CAT_GENERIC, CAT_WALL, CAT_SPECIAL],
                 lambda e: is_in_place(e) and u"grc" in family_text(e) and not_joined(e), "inplace_free"),
    "inplace_free": ([CAT_GENERIC, CAT_WALL, CAT_SPECIAL], lambda e: is_in_place(e) and not_joined(e), None),
}

CAT_LABEL = {"col": u"結構柱", "col_rect": u"結構柱(非正方形)", "beam": u"結構構架", "wall": u"牆", "wall_free": u"牆",
             "floor": u"樓板", "door": u"門", "win": u"窗",
             "plumb": u"衛浴設備", "plumb_free": u"衛浴設備", "toilet": u"衛浴設備(馬桶)",
             "toilet_free": u"衛浴設備(馬桶)", "sink": u"衛浴設備(洗手台)", "tub": u"衛浴設備(浴缸)",
             "furniture": u"家具", "equip_free": u"特製設備/一般模型", "light": u"照明設備", "casework": u"櫥櫃",
             "casework_parent": u"含櫥櫃的整組族群", "mep": u"機電構件",
             "generic": u"一般模型/專用設備", "railing_free": u"欄杆扶手", "railing": u"欄杆扶手",
             "stair_railing": u"欄杆扶手(樓梯)",
             "stairs": u"樓梯", "stairs_runs": u"樓梯", "stairs_landing": u"樓梯",
             "stairs_rail": u"樓梯", "stairs_rail2": u"樓梯",
             "grc": u"造型牆(內建族群)", "inplace": u"造型牆(內建族群)",
             "grc_free": u"造型牆(內建族群)", "inplace_free": u"造型牆(內建族群)"}


def not_joined(e):
    try:
        return JoinGeometryUtils.GetJoinedElements(e.Document, e).Count == 0
    except Exception:
        return False


def top_component(e):
    while getattr(e, "SuperComponent", None) is not None:
        e = e.SuperComponent
    return e


def candidates(doc, kind):
    if kind == "casework_parent":
        found = {}
        for e in FilteredElementCollector(doc).OfCategory(CAT_CASE).WhereElementIsNotElementType():
            if getattr(e, "SuperComponent", None) is None:
                continue
            p = top_component(e)
            if p.GroupId == ElementId.InvalidElementId and not p.Pinned:
                found[eid(p)] = p
        return [found[k] for k in sorted(found)]
    cats, ok, fallback = CANDIDATES[kind]

    els = []
    for cat in cats:
        els.extend(e for e in collect(doc, cat) if ok(e))
    if not els and fallback:
        return candidates(doc, fallback)
    els.sort(key=eid)
    return els


def pick(doc, rng, kind):
    els = candidates(doc, kind)
    if not els:
        raise SkipVariant(u"模型中沒有可用的%s" % CAT_LABEL[kind])
    return rng.choice(els)


def set_param_mm(el, bip, delta_mm):
    p = el.get_Parameter(bip)
    if p is None or p.IsReadOnly:
        raise SkipVariant(u"參數 %s 無法修改" % bip)
    p.Set(p.AsDouble() + delta_mm * MM)


def perp_dir(el):
    c = el.Location.Curve
    d = (c.GetEndPoint(1) - c.GetEndPoint(0)).Normalize()
    return XYZ(-d.Y, d.X, 0)


def along_host_dir(el):
    c = el.Host.Location.Curve
    return (c.GetEndPoint(1) - c.GetEndPoint(0)).Normalize()


# ---------------------------------------------------------------------------
# 錯誤種類：每個函式改一個構件，回傳一筆記錄（給答案表用）
# ---------------------------------------------------------------------------

def record(doc, kind, el, detail, expect):
    x, y, z = location_mm(el)
    return {
        "cat": CAT_LABEL[kind], "id": eid(el), "level": level_name(doc, el),
        "x": x, "y": y, "z": z, "detail": detail, "expect": expect,
    }


def op_delete(kind):
    def run(doc, rng):
        el = pick(doc, rng, kind)
        r = record(doc, kind, el, u"刪除（%s / 類型 %s）" % (
            el.Category.Name if el.Category is not None else u"", type_name(doc, el)), u"缺少 1")
        doc.Delete(el.Id)

        return [r]
    return run


def op_copy(kind, dx_mm, dy_mm):
    def run(doc, rng):
        el = pick(doc, rng, kind)
        if dx_mm == 0 and dy_mm == 0:
            detail = u"在同一位置重複建立一個"
        else:
            detail = u"複製一個到 (+%d, +%d) mm" % (dx_mm, dy_mm)
        r = record(doc, kind, el, detail, u"多餘 1")
        ElementTransformUtils.CopyElement(doc, el.Id, XYZ(dx_mm * MM, dy_mm * MM, 0))
        return [r]
    return run


def op_move(kind, mm, how, expect=u"位置偏移 1"):
    """how: 'x' 沿 X 軸、'perp' 垂直於構件方向、'along_host' 沿著所在牆。"""
    def run(doc, rng):
        unlock_constraints(doc)   # 鎖定的對齊會把同一直線上的其他牆、門一起拖走
        el = pick(doc, rng, kind)
        if how == "perp":
            v = perp_dir(el)
        elif how == "along_host":
            v = along_host_dir(el)
        else:
            v = XYZ(1, 0, 0)
        r = record(doc, kind, el, u"平移 %d mm（%s）" % (mm, how), expect)
        ElementTransformUtils.MoveElement(doc, el.Id, v * (mm * MM))
        return [r]
    return run


def other_types(doc, el):
    """可以換的其他類型（名稱不同）。先用 GetValidTypes，沒有的話找同類別、同種類的類型。"""
    cur_type = doc.GetElement(el.GetTypeId())
    cur_name = elem_name(cur_type)
    # 族群元件優先換成「同一個族群」的其他類型（例如洗手台換尺寸），不要換成別的東西（洗手台變馬桶）
    if isinstance(el, FamilyInstance) and not is_in_place(el):
        same = [i for i in el.Symbol.Family.GetFamilySymbolIds()
                if i != cur_type.Id and elem_name(doc.GetElement(i)) != cur_name]
        if same:
            same.sort(key=lambda i: elem_name(doc.GetElement(i)))
            return same
    ids = [i for i in el.GetValidTypes() if i != cur_type.Id]

    if not ids and cur_type.Category is not None:
        is_found = getattr(cur_type, "IsFoundationSlab", None)
        ids = [t.Id for t in FilteredElementCollector(doc).OfClass(cur_type.GetType())
               if t.Id != cur_type.Id and t.Category is not None
               and t.Category.Id == cur_type.Category.Id
               and getattr(t, "IsFoundationSlab", None) == is_found]
    ids = [i for i in ids if elem_name(doc.GetElement(i)) != cur_name]
    ids.sort(key=lambda i: elem_name(doc.GetElement(i)))
    return ids


def make_thicker_type(doc, cur_type, delta_mm):
    """模型只有一種樓板/牆類型時：複製一個類型，把最厚的那層加厚，模擬「厚度選錯」。"""
    cs = cur_type.GetCompoundStructure()
    if cs is None or cs.LayerCount == 0:
        return None
    idx = max(range(cs.LayerCount), key=lambda k: cs.GetLayerWidth(k))
    new_mm = int(round((cs.GetWidth() / MM) + delta_mm))
    base = u"%s 錯誤厚度%dmm" % (elem_name(cur_type), new_mm)
    existing = set(elem_name(t) for t in FilteredElementCollector(doc).OfClass(cur_type.GetType()))
    name, n = base, 2
    while name in existing:
        name, n = u"%s(%d)" % (base, n), n + 1
    new_type = cur_type.Duplicate(name)
    cs2 = new_type.GetCompoundStructure()
    cs2.SetLayerWidth(idx, cs2.GetLayerWidth(idx) + delta_mm * MM)
    new_type.SetCompoundStructure(cs2)
    return new_type.Id


def op_change_type(kind):
    def run(doc, rng):
        el = pick(doc, rng, kind)
        cur_type = doc.GetElement(el.GetTypeId())
        valid = other_types(doc, el)
        if valid:
            new_id = rng.choice(valid)
            note = u""
        elif isinstance(cur_type, HostObjAttributes):
            new_id = make_thicker_type(doc, cur_type, 50)
            note = u"（模型只有這一種類型，複製一個加厚 50mm 的類型）"
            if new_id is None:
                raise SkipVariant(u"%s 沒有其他可換的類型，也無法複製加厚" % CAT_LABEL[kind])
        else:
            raise SkipVariant(u"%s 沒有其他可換的類型" % CAT_LABEL[kind])
        new_type = doc.GetElement(new_id)
        if hasattr(new_type, "IsActive") and not new_type.IsActive:
            new_type.Activate()
            doc.Regenerate()
        r = record(doc, kind, el, u"類型「%s」改成「%s」%s" % (elem_name(cur_type), elem_name(new_type), note),
                   u"屬性錯誤 1")
        el.ChangeTypeId(new_id)
        return [r]
    return run


def op_rotate_column(deg):
    def run(doc, rng):
        unlock_constraints(doc)
        # 矩形柱轉 180 度、正方形柱轉 90 度外形都一樣（批改工具不算錯），轉 90 度時只挑非正方形的柱
        el = pick(doc, rng, "col_rect" if deg % 180 == 90 else "col")
        p = el.Location.Point
        axis = Line.CreateBound(p, p + XYZ.BasisZ)
        r = record(doc, "col", el, u"繞柱心旋轉 %d 度" % deg, u"旋轉錯誤 1")
        ElementTransformUtils.RotateElement(doc, el.Id, axis, deg * 3.141592653589793 / 180.0)
        return [r]
    return run


def op_column_top(delta_mm):
    def run(doc, rng):
        el = pick(doc, rng, "col")
        r = record(doc, "col", el, u"柱頂偏移 +%d mm（柱太高）" % delta_mm,
                   u"位置偏移 1（柱中心 Z 改變）")
        set_param_mm(el, BuiltInParameter.FAMILY_TOP_LEVEL_OFFSET_PARAM, delta_mm)
        return [r]
    return run


def op_beam_elevation(delta_mm):
    def run(doc, rng):
        el = pick(doc, rng, "beam")
        r = record(doc, "beam", el, u"起點/終點標高偏移 %d mm（梁放錯高度）" % delta_mm, u"位置偏移 1")
        set_param_mm(el, BuiltInParameter.STRUCTURAL_BEAM_END0_ELEVATION, delta_mm)
        set_param_mm(el, BuiltInParameter.STRUCTURAL_BEAM_END1_ELEVATION, delta_mm)
        return [r]
    return run


def op_wall_height(delta_mm):
    def run(doc, rng):
        el = pick(doc, rng, "wall")
        top = el.get_Parameter(BuiltInParameter.WALL_HEIGHT_TYPE)
        unconnected = top is None or top.AsElementId() == ElementId.InvalidElementId
        bip = BuiltInParameter.WALL_USER_HEIGHT_PARAM if unconnected else BuiltInParameter.WALL_TOP_OFFSET
        r = record(doc, "wall", el, u"牆高 +%d mm" % delta_mm,
                   u"可能抓不到（目前只比對牆底中心位置與類型）")
        set_param_mm(el, bip, delta_mm)
        return [r]
    return run


def op_sill(kind, delta_mm):
    def run(doc, rng):
        el = pick(doc, rng, kind)
        r = record(doc, kind, el, u"窗台/門檻高度 +%d mm" % delta_mm, u"位置偏移 1")
        set_param_mm(el, BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM, delta_mm)
        return [r]
    return run


def op_flip_door(doc, rng):
    els = [e for e in candidates(doc, "door") if e.CanFlipFacing]
    if not els:
        raise SkipVariant(u"沒有可以翻轉的門")
    el = rng.choice(els)
    r = record(doc, "door", el, u"門的開啟方向翻轉（flipFacing）",
               u"0 個錯誤（門窗開向不同只提醒、不扣分）")
    r["n"] = 0
    el.flipFacing()
    return [r]


def moves_with_host(e):
    """門窗、帷幕嵌板、面型族群等依附在主體（牆、樓板…）上，會跟著主體移動，不能另外移。
    注意：柱、梁、家具這類「樓層型」族群的 Host 會回傳樓層（Level），它們不會跟著動，
    一定要自己移——之前把它們當成依附構件跳過，結果整棟平移時柱子都沒動。"""
    # FamilyInstance、Opening（樓板/牆上的開口）都有 Host 屬性
    try:
        h = getattr(e, "Host", None)
    except Exception:
        h = None
    if h is not None:
        # 只有主體是「會一起移動的實體構件」（牆、樓板、其他族群、樓梯）才會被帶著走。
        # 主體是樓層、參考平面、工作平面的（例如以工作平面放置的一般模型）不會動，要自己移
        return is_physical_host(h)
    host_id = getattr(e, "HostId", None)   # 例如樓梯上的欄杆
    if host_id is not None and host_id != ElementId.InvalidElementId:
        return is_physical_host(e.Document.GetElement(host_id))
    return False


def is_physical_host(h):
    return isinstance(h, (HostObject, FamilyInstance, Stairs, Railing))


def movable_model_elements(doc):
    """模擬在 Revit 裡「全選 → 移動」：所有模型構件一起移，避免只移一部分時
    與沒移的構件之間的約束或接合出錯。
    之前會跳過「沒有定位資訊」的元素，結果豎井開口沒移動，整棟移完後它切到樓板的
    不同位置，樓板形狀改變就被判錯；現在不再跳過，真的不能移的交給 move_robust 剔除。"""
    ids = List[ElementId]()
    for e in FilteredElementCollector(doc).WhereElementIsNotElementType():
        cat = e.Category
        if cat is None or cat.CategoryType != CategoryType.Model:
            continue
        if e.ViewSpecific or e.GroupId != ElementId.InvalidElementId:   # 群組成員跟著群組動
            continue
        if isinstance(e, CurveElement):   # 草圖線等跟著主體走
            continue
        if type(e).__name__ in ("BasePoint", "InternalOrigin"):   # 專案基準點、測量點不要動
            continue
        if moves_with_host(e):
            continue
        ids.Add(e.Id)
    return ids


def unlock_constraints(doc):
    """解開所有鎖定的尺寸與對齊約束（只用在測試複本上，約束不會被批改）。回傳解開的數量。"""
    n = 0
    for d in FilteredElementCollector(doc).OfClass(Dimension):
        try:
            if d.NumberOfSegments > 0:
                for s in d.Segments:
                    if s.IsLocked:
                        s.IsLocked = False
                        n += 1
            elif d.IsLocked:
                d.IsLocked = False
                n += 1
        except Exception:
            pass
    return n


def move_robust(doc, ids, vec, skipped):
    """一次移動一批；整批失敗時對半拆開重試，只剔除真正不能移動的元素（記在 skipped）。"""
    try:
        ElementTransformUtils.MoveElements(doc, ids, vec)
        return
    except Exception:
        if ids.Count == 1:
            skipped.append(ids[0])
            return
    half = ids.Count // 2
    a, b = List[ElementId](), List[ElementId]()
    for i in range(ids.Count):
        (a if i < half else b).Add(ids[i])
    move_robust(doc, a, vec, skipped)
    move_robust(doc, b, vec, skipped)


def describe(doc, k):
    """元件 ID → 「類別 / 類型名稱 (ID)」，給使用者看哪些沒移好。"""
    e = doc.GetElement(ElementId(k))
    if e is None:
        return unicode(k)  # noqa: F821
    cat = e.Category.Name if e.Category is not None else u"?"
    return u"%s / %s (%s)" % (cat, type_name(doc, e), k)


def is_compared(e):
    """跟批改工具（Class1.cs 的 ShouldCompare）相同的判斷：會被比對的實體構件。"""
    cat = e.Category
    if cat is None or cat.CategoryType != CategoryType.Model or e.ViewSpecific:
        return False
    if cat.Id == ElementId(BuiltInCategory.OST_Mass):   # 量體是概念設計用，不比對
        return False
    bic_name = str(cat.BuiltInCategory)   # 欄杆的組成零件（欄杆柱、扶手…）跟著欄杆，不單獨比對
    if bic_name.startswith("OST_Railing") or bic_name in ("OST_StairsRailingBaluster", "OST_StairsRailingRail"):
        return False
    if isinstance(e, FamilyInstance):
        return getattr(e, "SuperComponent", None) is None and not isinstance(e, (Panel, Mullion))
    if isinstance(e, Wall):
        return not e.IsStackedWallMember
    if isinstance(e, (HostObject, Stairs, Railing, MEPCurve, Opening, DirectShape)):
        return True
    return cat.Id == ElementId(BuiltInCategory.OST_Ramps)


def inplace_sizes(doc):
    """內建族群（造型牆等）的外框尺寸（mm）。批改工具用外框比內建族群的外形，
    改一個構件時，旁邊接合的內建族群外形也可能跟著變（例如轉一片造型牆，下面的水箱底板也跟著轉）。"""
    sizes = {}
    for e in FilteredElementCollector(doc).WhereElementIsNotElementType():
        if is_compared(e) and is_in_place(e):
            bb = e.get_BoundingBox(None)
            if bb is not None:
                sizes[eid(e)] = ((bb.Max.X - bb.Min.X) / MM, (bb.Max.Y - bb.Min.Y) / MM, (bb.Max.Z - bb.Min.Z) / MM)
    return sizes


def compared_positions(doc):
    """批改工具會比對的所有構件（不只結構與門窗）：每個構件目前的位置（mm）。"""
    pos = {}
    for e in FilteredElementCollector(doc).WhereElementIsNotElementType():
        if is_compared(e):
            pos[eid(e)] = location_mm(e)
    return pos


def op_shift_all(dx_mm, dy_mm):
    def run(doc, rng):
        before = compared_positions(doc)
        ids = movable_model_elements(doc)
        if ids.Count == 0:
            raise SkipVariant(u"模型中沒有構件")
        notes = []

        # 被釘選的構件不能移動：先解除釘選，移完再釘回去
        pinned = []
        for i in ids:
            e = doc.GetElement(i)
            if e.Pinned:
                try:
                    e.Pinned = False
                    pinned.append(e)
                except Exception:
                    pass

        # 鎖住的尺寸 / 對齊（小鎖頭）會在移動時把構件再拖一次，造成移動兩倍
        # （例如樓板邊緣鎖在牆上：樓板自己移 3000，又被牆拖 3000）。這只是測試用的複本，先解鎖
        unlocked = unlock_constraints(doc)
        if unlocked:
            notes.append(u"解除 %d 個鎖定約束" % unlocked)

        vec = XYZ(dx_mm * MM, dy_mm * MM, 0)
        skipped = []
        move_robust(doc, ids, vec, skipped)
        if skipped:
            print(u"無法移動的元素（已略過）：" + u"；".join(describe(doc, eid(doc.GetElement(i))) for i in skipped[:20]))
            notes.append(u"略過 %d 個不能移動的元素" % len(skipped))
        doc.Regenerate()
        for e in pinned:
            try:
                e.Pinned = True
            except Exception:
                pass

        # 檢查：每個比對構件都應該剛好平移 (dx, dy, 0)
        def not_moved():
            after = compared_positions(doc)
            bad = []
            for k, (x0, y0, z0) in before.items():
                if k not in after:
                    continue
                x1, y1, z1 = after[k]
                if abs(x1 - x0 - dx_mm) > 5 or abs(y1 - y0 - dy_mm) > 5 or abs(z1 - z0) > 5:
                    bad.append((k, x1 - x0, y1 - y0, z1 - z0))
            return bad

        # 沒移好的（沒動、移兩倍、被接合拉偏）逐一補正差額，最多 3 輪
        bad = not_moved()
        fixed = set()
        for _ in range(3):
            if not bad:
                break
            for k, mx, my, mz in bad:
                e = doc.GetElement(ElementId(k))
                # 依附構件一般跟著主體走、不另外移；但欄杆的路徑可能沒跟著主體正確平移，仍要補正
                if e is None or e.GroupId != ElementId.InvalidElementId or \
                        (moves_with_host(e) and not isinstance(e, Railing)):
                    continue
                was_pinned = e.Pinned
                try:
                    if was_pinned:
                        e.Pinned = False
                    ElementTransformUtils.MoveElement(
                        doc, e.Id, XYZ((dx_mm - mx) * MM, (dy_mm - my) * MM, -mz * MM))
                    fixed.add(k)
                except Exception:
                    pass
                finally:
                    if was_pinned:
                        e.Pinned = True
            doc.Regenerate()
            bad = not_moved()
        if fixed:
            notes.append(u"補正 %d 個移動量不對的構件" % len(fixed))

        if bad:
            notes.append(u"⚠ 仍有 %d 個比對構件沒有正確平移（元件ID：%s）" % (
                len(bad), u", ".join(unicode(k) for k, _, _, _ in bad[:10])))  # noqa: F821
            # 詳細列出（類別 / 類型、實際移動量），方便找出原因
            print(u"沒有正確平移的比對構件：")
            for k, mx, my, mz in bad:
                print(u"  %s：實際移動 (%.0f, %.0f, %.0f) mm，應為 (%d, %d, 0)" % (describe(doc, k), mx, my, mz, dx_mm, dy_mm))
        expect = u"0 個錯誤（偏移校正後應完全吻合）" if not bad else \
                 u"應為 0，但有 %d 個構件沒正確平移，可能出現對應數量的錯誤" % len(bad)
        return [{"cat": u"全部", "id": u"", "level": u"", "x": 0, "y": 0, "z": 0,
                 "detail": u"整棟模型平移 (+%d, +%d) mm，共 %d 個構件%s" % (
                     dx_mm, dy_mm, ids.Count, u"".join(u"（%s）" % n for n in notes)),
                 "expect": expect, "n": 0}]   # 整棟偏移：校正後應完全吻合
    return run


# ---------------------------------------------------------------------------
# 衛浴、家具、燈具等一般構件
# ---------------------------------------------------------------------------

def center_xyz(el):
    x, y, z = location_mm(el)
    return XYZ(x * MM, y * MM, z * MM)


def move_dir(el):
    """依附在牆上的沿牆移動（才不會脫離主體），其他沿 X 軸。"""
    return along_host_dir(el) if is_hosted_in_wall(el) else XYZ(1, 0, 0)


def op_move_auto(kind, mm):
    def run(doc, rng):
        unlock_constraints(doc)
        el = pick(doc, rng, kind)
        r = record(doc, kind, el, u"平移 %d mm（類型 %s）" % (mm, type_name(doc, el)), u"位置偏移 1")
        ElementTransformUtils.MoveElement(doc, el.Id, move_dir(el) * (mm * MM))
        return [r]
    return run


def op_rotate(kind, deg):
    def run(doc, rng):
        unlock_constraints(doc)
        el = pick(doc, rng, kind)
        p = center_xyz(el)
        axis = Line.CreateBound(p, p + XYZ.BasisZ)
        r = record(doc, kind, el, u"原地旋轉 %d 度（類型 %s）" % (deg, type_name(doc, el)), u"旋轉錯誤 1")
        ElementTransformUtils.RotateElement(doc, el.Id, axis, deg * 3.141592653589793 / 180.0)
        return [r]
    return run


def bbox_center(el):
    bb = el.get_BoundingBox(None)
    return (bb.Min + bb.Max) * 0.5 if bb is not None else center_xyz(el)


def op_rotate_in_place(deg):
    """造型牆繞自己外框中心旋轉。Revit 沒有記錄內建族群的旋轉角，批改看到外框長寬互換 →「外形不同」1 個。
    只挑沒有接合幾何的，否則旁邊被它切掉的構件外形也會跟著變。"""
    def run(doc, rng):
        unlock_constraints(doc)
        el = pick(doc, rng, "grc_free")
        p = bbox_center(el)
        axis = Line.CreateBound(p, p + XYZ.BasisZ)
        r = record(doc, "grc_free", el, u"繞外框中心旋轉 %d 度（%s）" % (deg, family_text(el)),
                   u"外形不同 1（外框長寬互換）")
        ElementTransformUtils.RotateElement(doc, el.Id, axis, deg * 3.141592653589793 / 180.0)
        return [r]
    return run


OFFSET_PARAMS = (BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM, BuiltInParameter.INSTANCE_ELEVATION_PARAM,
                 BuiltInParameter.FAMILY_BASE_LEVEL_OFFSET_PARAM)


LEVEL_PARAMS = (BuiltInParameter.INSTANCE_REFERENCE_LEVEL_PARAM, BuiltInParameter.FAMILY_LEVEL_PARAM,
                BuiltInParameter.INSTANCE_SCHEDULE_ONLY_LEVEL_PARAM, BuiltInParameter.SCHEDULE_LEVEL_PARAM)


def shift_down(doc, el, dz, lower):
    """把構件往下移 dz（負值）到 lower 樓層。內建族群上下移動常常沒效果，依序試：
    移動指令 → 高度偏移參數 → 改樓層參數 → 複製到下面再刪掉原本的。
    每種方式各用一個子交易，外框真的往下 dz 才算成功（不成功就回復再試下一種）。
    回傳用了哪種方式，都不行回傳 None。"""
    bb0 = el.get_BoundingBox(None)
    target = [el]   # 複製法會換成新的構件

    def ok():
        doc.Regenerate()
        bb1 = target[0].get_BoundingBox(None)
        return bb1 is not None and abs((bb1.Min.Z - bb0.Min.Z) - dz) < 10 * MM

    def by_move():
        ElementTransformUtils.MoveElement(doc, el.Id, XYZ(0, 0, dz))

    def by_offset():
        for bip in OFFSET_PARAMS:
            p = el.get_Parameter(bip)
            if p is not None and not p.IsReadOnly and p.StorageType == StorageType.Double:
                p.Set(p.AsDouble() + dz)
                return
        raise Exception(u"沒有可改的高度偏移參數")

    def by_level():
        for bip in LEVEL_PARAMS:
            p = el.get_Parameter(bip)
            if p is not None and not p.IsReadOnly and p.StorageType == StorageType.ElementId:
                p.Set(lower.Id)
                return
        raise Exception(u"沒有可改的樓層參數")

    def by_copy():
        new_ids = list(ElementTransformUtils.CopyElement(doc, el.Id, XYZ(0, 0, dz)))
        if not new_ids:
            raise Exception(u"複製失敗")
        target[0] = doc.GetElement(new_ids[0])
        if not ok():
            return
        doc.Delete(el.Id)

    for how, fn in ((u"移動", by_move), (u"高度偏移參數", by_offset),
                    (u"改樓層參數", by_level), (u"複製到下一層再刪掉原本的", by_copy)):
        target[0] = el
        st = SubTransaction(doc)
        st.Start()
        try:
            fn()
            if ok():
                st.Commit()
                return how
        except Exception:
            pass
        st.RollBack()
    return None


def op_in_place_down_level(doc, rng):
    """造型牆放錯樓層：整片往下移一層（移動距離 = 所在樓層和下一層的高差）。
    移動後檢查外框真的往下了才算數，不行就換一片（子交易回復），都不行就跳過。"""
    unlock_constraints(doc)
    levels = sorted(FilteredElementCollector(doc).OfClass(Level), key=lambda lv: lv.Elevation)
    els = candidates(doc, "grc_free")
    rng.shuffle(els)
    tried = []
    for el in els:
        bb = el.get_BoundingBox(None)
        if bb is None:
            continue
        below = [lv for lv in levels if lv.Elevation <= bb.Min.Z + 1e-6]
        if len(below) < 2:
            continue
        cur, lower = below[-1], below[-2]
        dz = lower.Elevation - cur.Elevation
        r = record(doc, "grc_free", el, u"", u"位置錯誤 1（放錯樓層）")
        fam = family_text(el)   # 複製法會刪掉原本的構件，先記下名稱
        st = SubTransaction(doc)
        st.Start()
        try:
            how = shift_down(doc, el, dz, lower)
        except Exception as ex:
            how = None
            tried.append(u"%s：%s" % (fam, ex))
        if how is None:
            st.RollBack()
            tried.append(u"%s 四種方式都移不動" % fam)
            continue
        st.Commit()
        r["detail"] = u"整片從 %s 往下移到 %s（%.0f mm，用%s，%s）" % (
            elem_name(cur), elem_name(lower), dz / MM, how, fam)
        return [r]
    raise SkipVariant(u"沒有可以往下移一層的造型牆（%s）" % (u"；".join(tried[:5]) or u"下方都沒有樓層"))


def nearest(els, target, exclude_ids):
    """離 target 最近的構件（同一間浴室裡的其他設備）。"""
    t = center_xyz(target)
    best, best_d = None, None
    for e in els:
        if e.Id in exclude_ids:
            continue
        d = center_xyz(e).DistanceTo(t)
        if best is None or d < best_d:
            best, best_d = e, d
    return best


def op_bathroom_combo(doc, rng):
    """同一間浴室錯好幾個：少馬桶、洗手台移位、多一個浴缸（或其他衛浴設備）。"""
    toilet = pick(doc, rng, "toilet")
    used = [toilet.Id]
    sink = nearest(candidates(doc, "sink"), toilet, used)
    if sink is None:
        raise SkipVariant(u"找不到馬桶附近的洗手台")
    used.append(sink.Id)
    extra = nearest(candidates(doc, "tub"), toilet, used) or nearest(candidates(doc, "plumb"), toilet, used)
    if extra is None:
        raise SkipVariant(u"找不到第三個衛浴設備可以複製")

    recs = [record(doc, "toilet", toilet, u"刪除（類型 %s）" % type_name(doc, toilet), u"缺少 1"),
            record(doc, "sink", sink, u"平移 500 mm（類型 %s）" % type_name(doc, sink), u"位置偏移 1"),
            record(doc, "plumb", extra, u"複製一個到 (+1200, 0) mm（類型 %s）" % type_name(doc, extra), u"多餘 1")]
    ElementTransformUtils.MoveElement(doc, sink.Id, move_dir(sink) * (500 * MM))
    ElementTransformUtils.CopyElement(doc, extra.Id, XYZ(1200 * MM, 0, 0))
    doc.Delete(toilet.Id)
    return recs


# ---------------------------------------------------------------------------
# 樓梯與扶手
# ---------------------------------------------------------------------------

def stair_summary(st):
    return u"級高 %.1f / 級深 %.0f / 實際階數 %d / 所需階數 %d" % (
        st.ActualRiserHeight / MM, st.ActualTreadDepth / MM, st.ActualRisersNumber, st.DesiredRisersNumber)


def first_run(doc, st):
    runs = list(st.GetStairsRuns())
    if not runs:
        raise SkipVariant(u"樓梯沒有梯段")
    runs.sort(key=lambda i: i.Value if hasattr(i, "Value") else i.IntegerValue)
    return doc.GetElement(runs[0])


def op_stair(kind, expect, change):
    """通用樓梯修改：change(doc, st, rng) 做修改並回傳說明；答案表會附上修改前後的級高 / 級深 / 階數。"""
    def run(doc, rng):
        st = pick(doc, rng, kind)
        before = stair_summary(st)
        r = record(doc, "stairs", st, u"", expect)
        detail = change(doc, st, rng)
        doc.Regenerate()
        r["detail"] = u"%s（修改前：%s；修改後：%s）" % (detail, before, stair_summary(st))
        return [r]
    return run


def op_delete_stairs(doc, rng):
    st = pick(doc, rng, "stairs")
    n = st.GetAssociatedRailings().Count
    r = record(doc, "stairs", st, u"刪除整座樓梯（類型 %s，%s，連同依附的扶手 %d 個）" % (
        type_name(doc, st), stair_summary(st), n),
        u"缺少樓梯 1" + (u"＋缺少扶手 %d" % n if n else u""))
    doc.Delete(st.Id)
    return [r]


def ch_mirror(doc, st, rng):
    """以樓梯中心、垂直於第一段梯段方向的平面鏡射：上樓方向反過來，樓梯仍在原處。"""
    run = first_run(doc, st)
    d = None
    for c in run.GetStairsPath():
        d = c.GetEndPoint(1) - c.GetEndPoint(0)
        break
    if d is None:
        raise SkipVariant(u"讀不到梯段路徑")
    d = XYZ(d.X, d.Y, 0).Normalize()
    if not ElementTransformUtils.CanMirrorElement(doc, st.Id):
        raise SkipVariant(u"這座樓梯不能鏡射")
    plane = Plane.CreateByNormalAndOrigin(d, center_xyz(st))
    ElementTransformUtils.MirrorElements(doc, List[ElementId]([st.Id]), plane, False)
    return u"上樓方向畫反（以樓梯中心鏡射）"


def ch_top_level(doc, st, rng):
    p = st.get_Parameter(BuiltInParameter.STAIRS_TOP_LEVEL_PARAM)
    base = st.get_Parameter(BuiltInParameter.STAIRS_BASE_LEVEL_PARAM).AsElementId()
    levels = sorted(FilteredElementCollector(doc).OfClass(Level), key=lambda l: l.ProjectElevation)
    ids = [l.Id for l in levels]
    cur = p.AsElementId()
    if cur not in ids:
        raise SkipVariant(u"樓梯頂部沒有連到樓層")
    i = ids.index(cur)
    base_elev = doc.GetElement(base).ProjectElevation
    # 多跨一層（接到再上一層）；已經是最高層就改成少一層
    if i + 1 < len(levels):
        new = levels[i + 1]
    elif i - 1 >= 0 and levels[i - 1].ProjectElevation > base_elev:
        new = levels[i - 1]
    else:
        raise SkipVariant(u"沒有可以改的頂部樓層")
    old_name = elem_name(doc.GetElement(cur))
    p.Set(new.Id)
    return u"頂部樓層「%s」接成「%s」" % (old_name, elem_name(new))


def ch_param_mm(bip, delta_mm, label):
    def change(doc, st, rng):
        set_param_mm(st, bip, delta_mm)
        return u"%s %+d mm" % (label, delta_mm)
    return change


def ch_desired_risers(delta, label):
    def change(doc, st, rng):
        n = st.DesiredRisersNumber
        if n + delta < 3:
            raise SkipVariant(u"階數太少")
        st.DesiredRisersNumber = n + delta
        return u"%s：所需豎板數 %d → %d" % (label, n, n + delta)
    return change


def ch_tread(doc, st, rng):
    old = st.ActualTreadDepth
    for delta in (-20, 20):
        try:
            st.ActualTreadDepth = old + delta * MM
            return u"級深 %.0f → %.0f mm" % (old / MM, (old + delta * MM) / MM)
        except Exception:
            continue
    raise SkipVariant(u"級深無法修改（受樓梯類型的最小級深限制）")


def ch_ends_with_riser(doc, st, rng):
    run = first_run(doc, st)
    old = run.EndsWithRiser
    run.EndsWithRiser = not old
    return u"第一段梯段「以豎板結束」%s → %s" % (old, not old)


def ch_run_width(doc, st, rng):
    run = first_run(doc, st)
    old = run.ActualRunWidth
    new = max(600 * MM, old - 300 * MM)
    if abs(new - old) < 1 * MM:
        raise SkipVariant(u"梯段已經很窄")
    run.ActualRunWidth = new
    return u"第一段梯段寬度 %.0f → %.0f mm" % (old / MM, new / MM)


def stairs_using(doc, pred):
    return [s for s in FilteredElementCollector(doc).OfClass(Stairs) if pred(doc.GetElement(s.GetTypeId()))]


def op_landing_type_thickness(delta_mm):
    """直接改平台類型的厚度、名稱不變（學生常見：改了類型內容卻沒另存新類型）。"""
    def run(doc, rng):
        st = pick(doc, rng, "stairs_landing")
        stype = doc.GetElement(st.GetTypeId())
        lt = doc.GetElement(stype.LandingType) if isinstance(stype, StairsType) else None
        if not isinstance(lt, StairsLandingType):
            raise SkipVariant(u"讀不到平台類型")
        affected = stairs_using(doc, lambda t: isinstance(t, StairsType) and t.LandingType == lt.Id)
        old = lt.Thickness
        lt.Thickness = old + delta_mm * MM
        r = record(doc, "stairs", st, u"平台類型「%s」厚度 %.0f → %.0f mm（名稱不變）" % (
            elem_name(lt), old / MM, (old + delta_mm * MM) / MM),
            u"屬性錯誤 %d（所有使用此平台類型的樓梯）" % len(affected))
        return [r]
    return run


def op_stair_type_max_riser(delta_mm):
    def run(doc, rng):
        st = pick(doc, rng, "stairs")
        stype = doc.GetElement(st.GetTypeId())
        if not isinstance(stype, StairsType):
            raise SkipVariant(u"讀不到樓梯類型")
        affected = stairs_using(doc, lambda t: t is not None and t.Id == stype.Id)
        old = stype.MaxRiserHeight
        stype.MaxRiserHeight = old + delta_mm * MM
        r = record(doc, "stairs", st, u"樓梯類型「%s」最大級高 %.0f → %.0f mm（名稱不變）" % (
            elem_name(stype), old / MM, (old + delta_mm * MM) / MM),
            u"屬性錯誤 %d（所有使用此樓梯類型的樓梯）" % len(affected))
        return [r]
    return run


def op_delete_stair_railings(one_side):
    def run(doc, rng):
        st = pick(doc, rng, "stairs_rail2" if one_side else "stairs_rail")
        rails = sorted(stair_railings(doc, st), key=eid)
        targets = [rng.choice(rails)] if one_side else rails
        recs = [record(doc, "stair_railing", r,
                       (u"只留單側扶手：刪除其中一側（類型 %s）" if one_side else u"整座樓梯的扶手都刪除（類型 %s）")
                       % type_name(doc, r), u"缺少 1") for r in targets]
        # 同一座樓梯的扶手全部刪掉：批改算 1 個錯誤（只有第一筆計入預期錯誤數，其他列只是說明）
        for r in recs[1:]:
            r["n"] = 0
        doc.Delete(List[ElementId]([r.Id for r in targets]))
        return recs
    return run


def railing_height(rt):
    return rt.TopRailHeight


def op_railing_height(delta_mm, keep_name):
    """扶手高度錯：keep_name=False 複製新類型（名稱不同）；True 直接改原類型（名稱不變）。"""
    def run(doc, rng):
        r = pick(doc, rng, "stair_railing")
        rt = doc.GetElement(r.GetTypeId())
        if not isinstance(rt, RailingType):
            raise SkipVariant(u"讀不到扶手類型")
        old = railing_height(rt)
        new = old + delta_mm * MM
        if keep_name:
            affected = [x for x in FilteredElementCollector(doc).OfClass(Railing) if x.GetTypeId() == rt.Id]
            rt.TopRailHeight = new
            return [record(doc, "stair_railing", r, u"扶手類型「%s」高度 %.0f → %.0f mm（名稱不變）" % (
                elem_name(rt), old / MM, new / MM),
                u"屬性錯誤 %d（所有使用此扶手類型的扶手）" % len(affected))]
        existing = set(elem_name(t) for t in FilteredElementCollector(doc).OfClass(RailingType))
        name = u"%s %.0fmm" % (elem_name(rt), new / MM)
        while name in existing:
            name += u"_"
        nt = rt.Duplicate(name)
        nt.TopRailHeight = new
        rec = record(doc, "stair_railing", r, u"扶手高度 %.0f → %.0f mm（換成新類型「%s」）" % (
            old / MM, new / MM, name), u"屬性錯誤 1")
        r.ChangeTypeId(nt.Id)
        return [rec]
    return run


def op_stair_combo(doc, rng):
    """同一座樓梯錯好幾個：級高錯、只留單側扶手、梯段寬度不足。"""
    st = pick(doc, rng, "stairs_rail2")
    before = stair_summary(st)
    rails = sorted(stair_railings(doc, st), key=eid)
    victim = rng.choice(rails)
    rail_rec = record(doc, "stair_railing", victim, u"只留單側扶手（類型 %s）" % type_name(doc, victim), u"缺少 1")
    st_rec = record(doc, "stairs", st, u"", u"屬性錯誤 1（級高、梯段寬度）")
    d1 = ch_desired_risers(-2, u"級高錯")(doc, st, rng)
    d2 = ch_run_width(doc, st, rng)
    doc.Delete(victim.Id)
    doc.Regenerate()
    st_rec["detail"] = u"%s；%s（修改前：%s；修改後：%s）" % (d1, d2, before, stair_summary(st))
    return [st_rec, rail_rec]


# 隨機綜合錯誤不抽這些：整棟偏移、改類型內容（影響很多構件，錯誤數不好預期）、其他綜合題、
# 批改工具可能抓不到的（牆高、門開向）、對照組
RANDOM_EXCLUDE = (u"00_", u"15_", u"21_", u"26_", u"27_", u"39_", u"54_", u"55_", u"60_",
                  u"61_", u"62_", u"63_", u"64_")


def op_random_combo(count):
    """從結構與元件的錯誤種類中隨機抽 count 個，套用在同一個模型上。
    每個錯誤包在 SubTransaction 裡：做不出來的、或會連帶移動其他構件的（例如刪樓板讓站在上面的牆跑掉），
    只回復那一個，再抽下一個，直到湊滿 count 個——答案表寫幾個錯誤，模型就只有幾個地方不同。"""
    def run(doc, rng):
        pool = [(n, op) for n, op in VARIANTS if not n.startswith(RANDOM_EXCLUDE)]
        rng.shuffle(pool)
        recs, done = [], 0
        # 同一個構件不要被兩個錯誤改到：例如先複製一片造型牆、再把複製出來的那片轉 90 度，
        # 批改時只會算 1 個錯誤（多一片轉了方向的造型牆），答案表卻寫 2 個
        base_ids = set(eid(e) for e in FilteredElementCollector(doc).WhereElementIsNotElementType())
        touched = set()
        for name, op in pool:
            if done >= count:
                break
            before = compared_positions(doc)
            sizes = inplace_sizes(doc)
            sub = SubTransaction(doc)
            sub.Start()
            try:
                got = op(doc, rng)
                doc.Regenerate()
                targets = set(r["id"] for r in got if r.get("id") not in (None, u""))
                if any(k in touched or k not in base_ids for k in targets):
                    print(u"%s 的 [%s]：改到前面的錯誤已經改過（或新建）的構件，改抽別的錯誤" % (u"綜合題", name))
                    sub.RollBack()
                    continue
                moved, _ = side_effects(doc, before, targets, sizes)
                if moved:
                    print(u"%s 的 [%s]：會連帶移動其他構件（%s），改抽別的錯誤" % (
                        u"綜合題", name, u"；".join(u"%s %s" % (describe(doc, k), how) for k, how in moved[:3])))
                    sub.RollBack()
                    continue
                sub.Commit()
            except Exception:
                if sub.HasStarted() and not sub.HasEnded():
                    sub.RollBack()
                continue
            touched |= targets
            for r in got:
                r["detail"] = u"[%s] %s" % (name, r["detail"])
            recs.extend(got)
            done += 1
        if done < count:
            raise SkipVariant(u"只湊得出 %d 個錯誤（要 %d 個）" % (done, count))
        return recs
    return run


# 「全部錯誤各一個」不做這些：對照組、整棟偏移、改類型內容／材質（影響很多構件）、其他綜合題、只改名稱（0 個錯誤）
ALL_ONCE_EXCLUDE = (u"00_", u"26_", u"27_", u"39_", u"54_", u"55_", u"60_", u"61_", u"62_", u"63_", u"64_",
                    u"65_", u"66_", u"67_", u"68_", u"69_", u"70_", u"71_", u"72_", u"78_")


def all_levels(doc):
    return sorted(FilteredElementCollector(doc).OfClass(Level).ToElements(), key=lambda l: l.Elevation)


def middle_levels(doc):
    """上下都還有樓層的中間樓層（改它的高程，上下相連的構件才會跟著變）。"""
    levels = all_levels(doc)
    return levels[1:-1] or levels


def op_all_once(doc, rng):
    """每一種錯誤各做一個，放在同一個模型（綜合驗證用）。依清單順序做，不抽籤：
    每個錯誤包在 SubTransaction 裡，改到前面錯誤改過的構件、或會連帶移動其他構件的就回復、跳過那一種。
    最後再加兩個樓層的錯：一層名稱改掉（只提醒、不扣分）、另一層高程 +100 mm（1 個錯誤）。"""
    pool = [(n, op) for n, op in VARIANTS if not n.startswith(ALL_ONCE_EXCLUDE)]
    recs, skipped = [], []
    base_ids = set(eid(e) for e in FilteredElementCollector(doc).WhereElementIsNotElementType())
    touched = set()
    for name, op in pool:
        before = compared_positions(doc)
        sizes = inplace_sizes(doc)
        sub = SubTransaction(doc)
        sub.Start()
        try:
            got = op(doc, rng)
            doc.Regenerate()
            targets = set(r["id"] for r in got if r.get("id") not in (None, u""))
            if any(k in touched or k not in base_ids for k in targets):
                sub.RollBack()
                skipped.append(u"%s（構件已被前面的錯誤改過）" % name)
                continue
            moved, _ = side_effects(doc, before, targets, sizes)
            if moved:
                sub.RollBack()
                skipped.append(u"%s（會連帶移動其他構件）" % name)
                continue
            sub.Commit()
        except Exception as ex:
            if sub.HasStarted() and not sub.HasEnded():
                sub.RollBack()
            skipped.append(u"%s（%s）" % (name, ex))
            continue
        touched |= targets
        for r in got:
            r["detail"] = u"[%s] %s" % (name, r["detail"])
        recs.extend(got)

    # 樓層：名稱打錯（只提醒）＋另一層高程錯（每層算 1 個錯誤，構件換算回正確高度後照常比對）
    mids = middle_levels(doc)
    if len(mids) >= 2:
        lv_name, lv_elev = mids[0], mids[len(mids) // 2]
        try:
            old = lv_name.Name
            lv_name.Name = old + u"_改名"
            recs.append({"cat": u"樓層", "id": eid(lv_name), "level": old, "x": 0, "y": 0, "z": lv_name.Elevation * 304.8,
                         "detail": u"[樓層名稱錯] %s 改名為 %s" % (old, lv_name.Name),
                         "expect": u"0 個錯誤（樓層名稱不同只提醒、不扣分）", "n": 0})
        except Exception as ex:
            skipped.append(u"樓層名稱錯（%s）" % ex)
        try:
            z0 = lv_elev.Elevation
            lv_elev.Elevation = z0 + 100.0 / 304.8
            doc.Regenerate()
            recs.append({"cat": u"樓層", "id": eid(lv_elev), "level": lv_elev.Name, "x": 0, "y": 0, "z": z0 * 304.8,
                         "detail": u"[樓層高程錯] %s 的高程 +100 mm（上下相連的構件跟著變，批改時換算回來）" % lv_elev.Name,
                         "expect": u"屬性錯誤 1（樓層高程）", "n": 1})
        except Exception as ex:
            skipped.append(u"樓層高程錯（%s）" % ex)

    if skipped:
        print(u"全部錯誤各一個：跳過 %d 種" % len(skipped))
        for s in skipped:
            print(u"  " + s)
    if not recs:
        raise SkipVariant(u"一種錯誤都做不出來")
    return recs


def op_combo(*ops):

    def run(doc, rng):
        recs = []
        for op in ops:
            recs.extend(op(doc, rng))
            doc.Regenerate()
        return recs
    return run


def op_nothing(doc, rng):
    return [{"cat": u"", "id": u"", "level": u"", "x": 0, "y": 0, "z": 0,
             "detail": u"沒有改動（對照組）", "expect": u"0 個錯誤", "n": 0}]


# ---------------------------------------------------------------------------
# 只改名稱（對照組）：類型、族群、材質改名，尺寸和材質屬性都不變 → 批改應判 0 個錯誤
# ---------------------------------------------------------------------------

RENAMED = u"0 個錯誤（只改名稱）"
SIZE_W = (BuiltInParameter.DOOR_WIDTH, BuiltInParameter.WINDOW_WIDTH,
          BuiltInParameter.FAMILY_WIDTH_PARAM, BuiltInParameter.FAMILY_ROUGH_WIDTH_PARAM)
SIZE_H = (BuiltInParameter.DOOR_HEIGHT, BuiltInParameter.WINDOW_HEIGHT,
          BuiltInParameter.FAMILY_HEIGHT_PARAM, BuiltInParameter.FAMILY_ROUGH_HEIGHT_PARAM)


def id_int(i):
    return i.Value if hasattr(i, "Value") else i.IntegerValue


def set_name(e, name):
    try:
        e.Name = name
    except AttributeError:
        Element.Name.__set__(e, name)


def unique_name(existing, base):
    name, n = base, 2
    while name in existing:
        name, n = u"%s(%d)" % (base, n), n + 1
    return name


WIDTH_NAMES = (u"寬度", u"寬", u"Width")
HEIGHT_NAMES = (u"高度", u"高", u"Height")


def size_mm(fi, bips):
    """跟批改工具的 PutSizeMM 相同：先找內建參數、再依名稱找（自訂的「寬度」「寬」…），
    都是先看實體、再看類型，第一個有值的（mm）。"""
    names = WIDTH_NAMES if bips is SIZE_W else HEIGHT_NAMES
    sym = fi.Symbol
    found = []
    for bip in bips:
        found.append(fi.get_Parameter(bip))
        found.append(sym.get_Parameter(bip) if sym is not None else None)
    for n in names:
        found.append(fi.LookupParameter(n))
        found.append(sym.LookupParameter(n) if sym is not None else None)
    for p in found:
        if p is not None and p.StorageType == StorageType.Double and p.AsDouble() > 0:
            return p.AsDouble() / MM
    return None


def has_size(e):
    return size_mm(e, SIZE_W) is not None and size_mm(e, SIZE_H) is not None


def param_names(e):
    """構件（實體 + 類型）的長度參數名稱，找不到尺寸時印出來方便判斷參數叫什麼。"""
    names = set()
    for x in (e, getattr(e, "Symbol", None)):
        if x is None:
            continue
        for p in x.Parameters:
            if p.StorageType == StorageType.Double:
                names.add(p.Definition.Name)
    return u"、".join(sorted(names))


def floor_thickness(e):
    p = e.get_Parameter(BuiltInParameter.FLOOR_ATTR_THICKNESS_PARAM)
    return p.AsDouble() / MM if p is not None and p.HasValue and p.AsDouble() > 0 else None


def cm(v_mm):
    return u"%g" % round(v_mm / 10.0, 1)


def name_wall(doc, el, t):
    return u"%sCM" % cm(t.Width / MM)


def name_floor(doc, el, t):
    return u"%sCM" % cm(floor_thickness(el))


def name_door(doc, el, t):
    return u"門%sx%s" % (cm(size_mm(el, SIZE_W)), cm(size_mm(el, SIZE_H)))


def name_win(doc, el, t):
    return u"窗%sx%s" % (cm(size_mm(el, SIZE_W)), cm(size_mm(el, SIZE_H)))


def renamed_record(doc, el, detail):
    x, y, z = location_mm(el)
    return {"cat": el.Category.Name if el.Category is not None else u"", "id": eid(el),
            "level": level_name(doc, el), "x": x, "y": y, "z": z,
            "detail": detail, "expect": RENAMED, "n": 0}


def op_rename_type(kind, namer, ok=None):
    """把一個構件的類型改名（例如「RC 牆 10cm」→「10CM」），所有用這個類型的構件都跟著改。"""
    def run(doc, rng):
        all_els = candidates(doc, kind)
        els = [e for e in all_els if ok is None or ok(e)]
        if not els:
            hint = u"（第一個%s的數值參數：%s）" % (CAT_LABEL[kind], param_names(all_els[0])) \
                if all_els and ok is has_size else u""
            raise SkipVariant(u"模型中沒有可改名的%s%s" % (CAT_LABEL[kind], hint))
        el = rng.choice(els)
        t = doc.GetElement(el.GetTypeId())
        old = elem_name(t)
        existing = set(elem_name(x) for x in FilteredElementCollector(doc).OfClass(t.GetType()))
        new = unique_name(existing, namer(doc, el, t))
        set_name(t, new)
        n = len([e for e in FilteredElementCollector(doc).WhereElementIsNotElementType()
                 if e.GetTypeId() == t.Id and is_compared(e)])
        return [renamed_record(doc, el, u"%s類型「%s」改名為「%s」（%d 個構件跟著改，尺寸、材質不變）" % (
            CAT_LABEL[kind], old, new, n))]
    return run


def op_rename_in_place(doc, rng):
    """手畫的內建族群（造型牆）改名：族群和類型名稱都改成 Revit 預設的「一般模型 1」。"""
    els = [e for e in FilteredElementCollector(doc).OfClass(FamilyInstance)
           if is_in_place(e) and is_compared(e) and e.GroupId == ElementId.InvalidElementId]
    els.sort(key=eid)
    grc = [e for e in els if u"grc" in family_text(e)]
    if not (grc or els):
        raise SkipVariant(u"模型中沒有內建族群")
    el = rng.choice(grc or els)
    fam, sym = el.Symbol.Family, el.Symbol
    old = u"%s / %s" % (fam.Name, elem_name(sym))
    fams = set(f.Name for f in FilteredElementCollector(doc).OfClass(Family))
    new = unique_name(fams, u"一般模型 1")
    set_name(fam, new)
    set_name(sym, new)
    return [renamed_record(doc, el, u"內建族群「%s」改名為「%s」（外形、材質不變）" % (old, new))]


def first_material_users(doc):
    """材質 Id → (材質, 把它當作第一個材質的比對構件)；批改工具記錄的就是第一個材質。"""
    users = {}
    for e in FilteredElementCollector(doc).WhereElementIsNotElementType():
        if not is_compared(e):
            continue
        ids = list(e.GetMaterialIds(False))
        if ids:
            m = doc.GetElement(ids[0])
            if isinstance(m, Material):
                users.setdefault(id_int(m.Id), (m, []))[1].append(e)
    return users


def op_rename_material(names, new_base):
    """材質改名（例如「磚、一般、紅色」→「紅磚」），類別、顏色、透明度、密度都不變。
    names 依序找：先找名稱完全相同的，再找名稱包含它的。"""
    def run(doc, rng):
        users = first_material_users(doc)
        found = None
        for w in names:
            for k in sorted(users):
                if elem_name(users[k][0]) == w:
                    found = users[k]
                    break
            if found:
                break
        if found is None:
            for w in names:
                hits = [users[k] for k in sorted(users) if w in elem_name(users[k][0])]
                if hits:
                    found = max(hits, key=lambda h: len(h[1]))
                    break
        if found is None:
            raise SkipVariant(u"模型中沒有材質：%s" % u"、".join(names))
        m, els = found
        old = elem_name(m)
        existing = set(elem_name(x) for x in FilteredElementCollector(doc).OfClass(Material))
        new = unique_name(existing, new_base)
        set_name(m, new)
        return [renamed_record(doc, sorted(els, key=eid)[0],
                               u"材質「%s」改名為「%s」（%d 個構件使用，類別、顏色、密度不變）" % (old, new, len(els)))]
    return run


def op_material_recolor(doc, rng):
    """反例：材質改名「而且」換了顏色 → 每個使用這個材質的構件都應該判材質不同。
    挑使用構件最少的材質（避開內建族群用到的，它們的材質是從幾何面收集的）。"""
    users = first_material_users(doc)
    in_place = set()
    for e in FilteredElementCollector(doc).OfClass(FamilyInstance):
        if is_in_place(e):
            in_place.update(id_int(i) for i in e.GetMaterialIds(False))
    choices = sorted((len(v[1]), k) for k, v in users.items()
                     if k not in in_place and not any(is_in_place(e) for e in v[1]))
    if not choices:
        raise SkipVariant(u"找不到可以換顏色的材質")
    m, els = users[choices[0][1]]
    old = elem_name(m)
    c = m.Color
    new_color = Color(255 - c.Red, 255 - c.Green, 255 - c.Blue) if c is not None and c.IsValid else Color(255, 0, 255)
    existing = set(elem_name(x) for x in FilteredElementCollector(doc).OfClass(Material))
    new = unique_name(existing, u"自訂材質")
    set_name(m, new)
    m.Color = new_color
    return [{"cat": els[0].Category.Name if els[0].Category is not None else u"", "id": eid(els[0]),
             "level": level_name(doc, els[0]), "x": location_mm(els[0])[0], "y": location_mm(els[0])[1],
             "z": location_mm(els[0])[2],
             "detail": u"材質「%s」改名為「%s」，顏色也換成 (%d,%d,%d)（%d 個構件使用）" % (
                 old, new, new_color.Red, new_color.Green, new_color.Blue, len(els)),
             "expect": u"屬性錯誤 %d（材質顏色不同）" % len(els), "n": len(els)}]



VARIANTS = [
    (u"00_沒改變", op_nothing),
    (u"01_少一根柱", op_delete("col")),
    (u"02_多一根柱", op_copy("col", 2000, 0)),
    (u"03_重複柱_同位置", op_copy("col", 0, 0)),
    (u"04_柱位置偏移300", op_move("col", 300, "x")),
    (u"05_柱尺寸錯", op_change_type("col")),
    (u"06_柱旋轉90度", op_rotate_column(90)),
    (u"07_柱高度錯", op_column_top(500)),
    (u"08_少一根梁", op_delete("beam")),
    (u"09_梁尺寸錯", op_change_type("beam")),
    (u"10_梁位置偏移300", op_move("beam", 300, "perp")),
    (u"11_梁標高錯", op_beam_elevation(-300)),
    (u"12_少一面牆", op_delete("wall_free")),
    (u"13_牆類型錯", op_change_type("wall")),
    (u"14_牆位置偏移600", op_move("wall_free", 600, "perp")),
    (u"15_牆高度錯", op_wall_height(1000)),
    (u"16_少一塊樓板", op_delete("floor")),
    (u"17_樓板類型錯", op_change_type("floor")),
    (u"18_少一扇門", op_delete("door")),
    (u"19_門類型錯", op_change_type("door")),
    (u"20_門位置偏移500", op_move("door", 500, "along_host")),
    (u"21_門開向相反", op_flip_door),
    (u"22_少一扇窗", op_delete("win")),
    (u"23_窗類型錯", op_change_type("win")),
    (u"24_窗位置偏移500", op_move("win", 500, "along_host")),
    (u"25_窗台高度錯", op_sill("win", 300)),
    (u"26_整棟模型偏移", op_shift_all(5000, 3000)),
    (u"27_錯一堆", op_combo(op_delete("col"), op_change_type("beam"),
                          op_delete("win"), op_move("wall_free", 600, "perp"))),

    # ---- 衛浴、家具、燈具等 ----
    (u"28_少一個馬桶", op_delete("toilet")),
    (u"29_馬桶位置放錯", op_move_auto("toilet", 800)),
    (u"30_馬桶方向錯", op_rotate("toilet_free", 180)),
    (u"31_洗手台類型錯", op_change_type("sink")),
    (u"32_少一件家具或設備", op_delete("furniture")),
    (u"33_多一件家具或設備", op_copy("furniture", 1500, 0)),
    (u"34_家具或設備位置偏移500", op_move_auto("furniture", 500)),
    (u"35_馬桶重複放置", op_copy("toilet", 0, 0)),

    (u"36_少一個櫥櫃", op_delete("casework")),
    (u"37_少一段欄杆", op_delete("railing_free")),
    (u"38_少一個一般模型或設備", op_delete("generic")),
    (u"39_浴室錯一堆", op_bathroom_combo),

    # ---- 樓梯：整座 ----
    (u"40_少一座樓梯", op_delete_stairs),
    (u"41_樓梯位置偏移500", op_move("stairs", 500, "x", expect=u"位置偏移 1（依附的扶手也跟著偏移）")),
    (u"42_樓梯上樓方向相反", op_stair("stairs_runs", u"方向錯誤 1", ch_mirror)),
    (u"43_樓梯類型錯", op_change_type("stairs")),
    (u"44_樓梯重複建立", op_copy("stairs", 0, 0)),
    # ---- 樓梯：高度 / 樓層 ----
    (u"45_樓梯頂部樓層接錯", op_stair("stairs", u"屬性錯誤 1（頂部樓層、階數或級高）", ch_top_level)),
    (u"46_樓梯底部偏移錯", op_stair("stairs", u"屬性錯誤 1（底部偏移）",
                                ch_param_mm(BuiltInParameter.STAIRS_BASE_OFFSET, 150, u"底部偏移"))),
    (u"47_樓梯沒到頂", op_stair("stairs", u"屬性錯誤 1（頂部偏移、級高）",
                              ch_param_mm(BuiltInParameter.STAIRS_TOP_OFFSET, -300, u"頂部偏移"))),
    # ---- 樓梯：踏階 ----
    (u"48_級高錯", op_stair("stairs", u"屬性錯誤 1（級高、所需階數）", ch_desired_risers(-2, u"級高變大"))),
    (u"49_階數錯_樓梯未完成", op_stair("stairs", u"屬性錯誤 1（所需階數與實際階數不符）",
                                    ch_desired_risers(2, u"階數不足"))),
    (u"50_級深錯", op_stair("stairs", u"屬性錯誤 1（級深）", ch_tread)),
    (u"51_梯段豎板起訖設定錯", op_stair("stairs_runs", u"屬性錯誤 1（以豎板結束）", ch_ends_with_riser)),
    # ---- 樓梯：梯段 / 平台 ----
    (u"52_梯段寬度不足", op_stair("stairs_runs", u"屬性錯誤 1（梯段寬度）", ch_run_width)),
    (u"53_樓梯方向轉錯90度", op_rotate("stairs", 90)),
    (u"54_平台厚度錯_類型改了沒改名", op_landing_type_thickness(50)),
    (u"55_最大級高錯_類型改了沒改名", op_stair_type_max_riser(20)),
    # ---- 樓梯：扶手 ----
    (u"56_樓梯少扶手", op_delete_stair_railings(one_side=False)),
    (u"57_樓梯只有單側扶手", op_delete_stair_railings(one_side=True)),
    (u"58_扶手類型錯", op_change_type("stair_railing")),
    (u"59_扶手高度錯", op_railing_height(-200, keep_name=False)),
    (u"60_扶手高度錯_類型改了沒改名", op_railing_height(-200, keep_name=True)),
    # ---- 樓梯：綜合 ----
    (u"61_樓梯錯一堆", op_stair_combo),

    # ---- 結構＋元件的隨機綜合錯誤 ----
    (u"62_綜合錯一堆_隨機10個", op_random_combo(10)),
    (u"63_綜合錯一堆A_隨機8個", op_random_combo(8)),
    (u"64_綜合錯一堆B_隨機12個", op_random_combo(12)),
    # 只改名稱（對照組）：學生自己取類型、材質名稱，尺寸和材質屬性都對 → 應該判 0 個錯誤
    (u"65_牆類型改名", op_rename_type("wall", name_wall)),
    (u"66_樓板類型改名", op_rename_type("floor", name_floor, lambda e: floor_thickness(e) is not None)),
    (u"67_門窗類型改名", op_combo(op_rename_type("door", name_door, has_size),
                                op_rename_type("win", name_win, has_size))),
    (u"68_造型牆改名", op_rename_in_place),
    (u"69_磚材質改名", op_rename_material([u"磚、一般、紅色", u"磚"], u"紅磚")),
    (u"70_混凝土與玻璃材質改名", op_combo(
        op_rename_material([u"混凝土 - 現場澆注混凝土", u"混凝土"], u"RC"),
        op_rename_material([u"Glass", u"玻璃"], u"清玻璃"))),
    (u"71_全部改名綜合", op_combo(
        op_rename_type("wall", name_wall),
        op_rename_type("floor", name_floor, lambda e: floor_thickness(e) is not None),
        op_rename_type("door", name_door, has_size),
        op_rename_type("win", name_win, has_size),
        op_rename_in_place,
        op_rename_material([u"磚、一般、紅色", u"磚"], u"紅磚"),
        op_rename_material([u"混凝土 - 現場澆注混凝土", u"混凝土"], u"RC"),
        op_rename_material([u"Glass", u"玻璃"], u"清玻璃"))),
    # 反例：材質改名又換顏色 → 不能因為「只是改名」就放過
    (u"72_材質改名且換顏色", op_material_recolor),
    # 手畫的造型牆（內建族群）：整片的錯誤。外形畫錯要在 Revit 手動編輯，API 改不了內建族群的草圖
    (u"73_少一片造型牆", op_delete("grc")),
    (u"74_造型牆偏移500", op_move("grc", 500, "x")),
    (u"75_造型牆重複", op_copy("grc", 0, 0)),
    (u"76_造型牆放錯樓層", op_in_place_down_level),
    (u"77_造型牆轉90度", op_rotate_in_place(90)),
    # 最後總驗證：上面每一種錯誤各一個＋樓層名稱錯（提醒）＋樓層高程錯，全部放在同一個模型
    (u"78_全部錯誤各一個", op_all_once),
]


# ---------------------------------------------------------------------------
# 開檔 / 存檔
# ---------------------------------------------------------------------------

def remove_with_backups(dst):
    """刪掉輸出檔以及 Revit 的備份檔（xxx.0001.rvt、xxx.0002.rvt…）。"""
    folder = os.path.dirname(dst)
    stem = os.path.splitext(os.path.basename(dst))[0]
    backup = re.compile(re.escape(stem) + r"\.\d{4}\.rvt$", re.IGNORECASE | re.UNICODE)
    for fn in os.listdir(folder):
        if fn == os.path.basename(dst) or backup.match(fn):
            try:
                os.remove(os.path.join(folder, fn))
            except OSError:
                pass


def open_variant(open_src, workshared):
    """非工作共用：開暫存複本（main 先複製好，原檔不會被改到）。
    工作共用：從原檔分離開啟。"""
    if workshared:
        opts = OpenOptions()
        opts.DetachFromCentralOption = DetachFromCentralOption.DetachAndPreserveWorksets
        return app.OpenDocumentFile(ModelPathUtils.ConvertUserVisiblePathToModelPath(open_src), opts)
    return app.OpenDocumentFile(open_src)


def save_variant(doc, dst, workshared):
    """一律另存成新檔：存到原本不存在的路徑時 Revit 不會產生 .0001 備份。"""
    remove_with_backups(dst)
    opts = SaveAsOptions()
    opts.OverwriteExistingFile = True
    opts.MaximumBackups = 1
    if workshared:
        ws = WorksharingSaveAsOptions()
        ws.SaveAsCentral = True
        opts.SetWorksharingOptions(ws)
    doc.SaveAs(dst, opts)


MAX_TRIES = 10   # Revit 拒絕修改、或會連帶移動其他構件時，換別的構件再試幾次


def compare_tolerance_mm(e):
    """跟批改工具相同的位置容許誤差：超過這個距離，批改時就會被當成錯誤。"""
    cat = e.Category
    key = cat.Id if cat is not None else None
    def is_cat(bic):
        return key is not None and key == ElementId(bic)
    if is_cat(BuiltInCategory.OST_StructuralFraming):
        return 100
    if any(is_cat(b) for b in (BuiltInCategory.OST_Walls, BuiltInCategory.OST_Floors, BuiltInCategory.OST_Roofs,
                               BuiltInCategory.OST_Ceilings, BuiltInCategory.OST_StairsRailing)):
        return 500
    if is_cat(BuiltInCategory.OST_Stairs):
        return 300
    if isinstance(e, FamilyInstance) and not any(is_cat(b) for b in (
            BuiltInCategory.OST_StructuralColumns, BuiltInCategory.OST_Doors, BuiltInCategory.OST_Windows)):
        return 100
    return 50


def host_eid(e):
    """構件依附的主體 Id（沒有就回傳 None）。"""
    try:
        h = getattr(e, "Host", None)
    except Exception:
        h = None
    if h is not None:
        return eid(h)
    hid = getattr(e, "HostId", None)
    if hid is not None and hid != ElementId.InvalidElementId:
        return hid.Value if hasattr(hid, "Value") else hid.IntegerValue
    return None


def attached_to(e, points):
    """線型構件（梁）的端點是否接在這些位置附近（水平 1m 內、高度差 4m 內）——
    跟批改工具判斷「柱錯了、接在柱上的梁跟著動，算同一個錯誤」的規則相同。"""
    loc = e.Location
    if not points or not isinstance(loc, LocationCurve):
        return False
    for p in (loc.Curve.GetEndPoint(0), loc.Curve.GetEndPoint(1)):
        px, py, pz = p.X / MM, p.Y / MM, p.Z / MM
        for (tx, ty, tz) in points:
            if ((px - tx) ** 2 + (py - ty) ** 2) ** 0.5 < 1000 and abs(pz - tz) < 4000:
                return True
    return False


def side_effects(doc, before, target_ids, sizes_before=None):

    """修改後，除了這個錯誤本身要改的構件以外，還有哪些構件被連帶移動或刪除
    （超過批改的容許誤差、會被多報錯的才算）。依附在被修改構件上的（例如樓梯的扶手）不算。
    回傳 (被移動的, 被刪除的)。"""
    after = compared_positions(doc)
    moved, deleted = [], []
    # 被修改的柱原本的位置：接在柱上的梁（端點在 1m 內）跟著動是必然的，批改工具會算在柱的錯誤裡
    def is_column(t):
        te = doc.GetElement(ElementId(t))
        return te is not None and te.Category is not None and \
            te.Category.Id == ElementId(BuiltInCategory.OST_StructuralColumns)
    target_pts = [before[t] for t in target_ids if t in before and is_column(t)]
    for k, (x0, y0, z0) in before.items():
        if k in target_ids:
            continue
        if k not in after:
            deleted.append((k, u"被刪除"))
            continue
        e = doc.GetElement(ElementId(k))
        if e is None or host_eid(e) in target_ids or attached_to(e, target_pts):
            continue
        x1, y1, z1 = after[k]
        dx, dy, dz = x1 - x0, y1 - y0, z1 - z0
        tol = compare_tolerance_mm(e)
        loc = e.Location
        if isinstance(loc, LocationCurve):
            # 線型構件（梁、牆）：沿著自己方向的偏移只是長度改變，跟批改工具一樣不算；只看側向偏移
            p0, p1 = loc.Curve.GetEndPoint(0), loc.Curve.GetEndPoint(1)
            ux, uy = p1.X - p0.X, p1.Y - p0.Y
            length = (ux * ux + uy * uy) ** 0.5
            if length > 1e-6:
                ux, uy = ux / length, uy / length
                along = abs(dx * ux + dy * uy)
                perp = abs(dx * uy - dy * ux)
                if perp > tol or abs(dz) > tol or along > max(tol, min(1000.0, 0.4 * length / MM)):
                    moved.append((k, u"移動 %.0f mm" % ((dx * dx + dy * dy + dz * dz) ** 0.5)))
                continue
        d = (dx * dx + dy * dy + dz * dz) ** 0.5
        if d > tol:
            moved.append((k, u"移動 %.0f mm" % d))
    # 內建族群：位置沒動，但外形（外框長寬高）變了超過批改工具的 10mm，也算連帶影響
    if sizes_before:
        for k, (a0, b0, c0) in sizes_before.items():
            if k in target_ids:
                continue
            e = doc.GetElement(ElementId(k))
            if e is None or host_eid(e) in target_ids:
                continue
            bb = e.get_BoundingBox(None)
            if bb is None:
                continue
            a1, b1, c1 = (bb.Max.X - bb.Min.X) / MM, (bb.Max.Y - bb.Min.Y) / MM, (bb.Max.Z - bb.Min.Z) / MM
            if abs(a1 - a0) > 10 or abs(b1 - b0) > 10 or abs(c1 - c0) > 10:
                moved.append((k, u"外形改變（%.0f×%.0f×%.0f → %.0f×%.0f×%.0f mm）" % (a0, b0, c0, a1, b1, c1)))
    return moved, deleted


# 整棟偏移本來就會移動所有構件，不檢查；其他變體（包括綜合題）一律要求「只改到要改的構件」，
# 有連帶移動就回復、換別的構件或別的錯誤重試
COMBO_PREFIXES = (u"26_",)



def try_once(doc, name, op, rng):
    """在一個交易裡做一次修改。成功回傳記錄，失敗回傳 (None, 錯誤訊息)；文件會回到原狀。
    單一錯誤的變體若連帶移動了其他構件（例如鎖在一起的牆被一起拖走），整筆回復、換別的構件重試，
    確保答案表寫幾個錯誤，模型就只有幾個地方不同。"""
    # 整棟偏移本來就會移動所有構件；「全部錯誤各一個」每種錯誤自己檢查過，最後的樓層高程錯本來就會移動構件
    check_side = not name.startswith((u"26_", u"78_"))
    strict = not name.startswith(COMBO_PREFIXES)
    before = compared_positions(doc) if check_side else None
    sizes = inplace_sizes(doc) if check_side else None
    t = Transaction(doc, u"產生錯誤：" + name)
    pre = SwallowWarnings()
    fho = t.GetFailureHandlingOptions()
    fho.SetFailuresPreprocessor(pre)
    t.SetFailureHandlingOptions(fho)
    t.Start()
    try:
        recs = op(doc, rng)
    except SkipVariant:
        t.RollBack()
        raise
    except Exception as ex:
        t.RollBack()
        return None, unicode(ex)  # noqa: F821

    moved, deleted = [], []
    if check_side:
        doc.Regenerate()
        targets = set(r["id"] for r in recs if r.get("id") not in (None, u""))
        moved, deleted = side_effects(doc, before, targets, sizes)
        if moved and strict:
            msg = u"會連帶移動其他構件（%s）" % u"；".join(
                u"%s %s" % (describe(doc, k), how) for k, how in moved[:3])
            t.RollBack()
            print(u"%s：%s，改挑別的構件" % (name, msg))
            return None, msg

    if t.Commit() != TransactionStatus.Committed:
        return None, u"；".join(pre.errors) or u"交易被回復"
    if pre.resolved:
        # 同樣的訊息合併計數，例如「無法保持接合元素 → DetachElements ×20」
        counts = []
        for msg in pre.resolved:
            for c in counts:
                if c[0] == msg:
                    c[1] += 1
                    break
            else:
                counts.append([msg, 1])
        recs[0]["detail"] += u"（Revit 自動處理：%s）" % u"；".join(
            m if n == 1 else u"%s ×%d" % (m, n) for m, n in counts)

    # 綜合題的連帶移動、以及所有變體的連帶刪除：記在答案表
    extra = moved + deleted
    if extra:
        print(u"%s 連帶影響的構件：" % name)
        for k, how in extra:
            print(u"  %s：%s" % (describe(doc, k), how))
        recs[0]["detail"] += u"（⚠ 連帶影響 %d 個其他構件：%s）" % (
            len(extra), u"；".join(u"%s %s" % (describe(doc, k), how) for k, how in extra[:5]))
        recs[0]["expect"] += u"（另有 %d 個連帶變動，批改可能多報）" % len(extra)
    return recs, None


# ---------------------------------------------------------------------------
# 重建全部構件（模擬學生自己從頭建模：UniqueId 全部換新）
# ---------------------------------------------------------------------------

REBUILD_POS_TOL = 10.0     # 重建前後定位點、線型構件側向位置的容許誤差（mm）
REBUILD_ANGLE_TOL = 0.5    # 旋轉角容許誤差（度）
REBUILD_BOX_TOL = 50.0     # 用外框定位的構件（樓板、樓梯、欄杆…）：接合處理可能讓外框差一點
REBUILD_SHAPE_TOL = 10.0   # 內建族群：批改工具用外框比外形，誤差 10mm 以上就算錯
REBUILD_ROUNDS = 4         # 對不上時，保留相關構件再試的最多輪數
REBUILD_LOG = []           # 重建核對紀錄（對不上的構件），main 最後寫成 CSV


def related_ids(doc, e):
    """跟這個構件綁在一起的構件：接合、切割（空心族群、實體切割）、主體、所在的面。
    重建時這些要一起保留，不然原構件刪掉後關係斷掉，位置或外形會跑掉。"""
    out = set()
    getters = (lambda: JoinGeometryUtils.GetJoinedElements(doc, e),
               lambda: InstanceVoidCutUtils.GetElementsBeingCut(e),
               lambda: InstanceVoidCutUtils.GetCuttingVoidInstances(e),
               lambda: SolidSolidCutUtils.GetSolidsBeingCut(e),
               lambda: SolidSolidCutUtils.GetCuttingSolids(e))
    for get in getters:
        try:
            for i in get():
                out.add(id_int(i))
        except Exception:
            pass
    h = host_eid(e)
    if h:
        out.add(h)
    try:
        hf = getattr(e, "HostFace", None)
        if hf is not None and hf.ElementId != ElementId.InvalidElementId:
            out.add(id_int(hf.ElementId))
    except Exception:
        pass
    out.discard(eid(e))
    return out


def touching_ids(doc, e, margin_mm=100.0):
    """外框碰到這個構件（含 margin）的模型構件。"""
    bb = e.get_BoundingBox(None)
    if bb is None:
        return set()
    d = XYZ(margin_mm * MM, margin_mm * MM, margin_mm * MM)
    try:
        f = BoundingBoxIntersectsFilter(Outline(bb.Min - d, bb.Max + d))
        ids = set()
        for x in FilteredElementCollector(doc).WherePasses(f).WhereElementIsNotElementType():
            if x.Category is not None and x.Category.CategoryType == CategoryType.Model and not x.ViewSpecific:
                ids.add(eid(x))
        ids.discard(eid(e))
        return ids
    except Exception:
        return set()


def initial_keep(doc):
    """一開始就保留原構件的：
    - 內建族群（複製後可能變成另一個族群名稱）＋跟它接合、切割、依附的構件
    - 會切割其他構件的空心族群（電梯開口、車道空心等，複製後常會不見）＋被它切割的構件"""
    keep = set()
    for x in FilteredElementCollector(doc).WhereElementIsNotElementType():
        try:
            if is_in_place(x):
                keep.add(eid(x))
                keep |= related_ids(doc, x)
            elif isinstance(x, FamilyInstance) and InstanceVoidCutUtils.IsVoidInstanceCuttingElement(x):
                keep.add(eid(x))
                keep |= related_ids(doc, x)
        except Exception:
            pass
    return keep


def rebuild_targets(doc, keep):
    """要重建的構件：批改工具會比對的構件（含門窗、樓梯上的欄杆）＋模型群組，扣掉要保留的。
    不含：群組成員（跟著群組重建）、帷幕嵌板與豎框（跟著帷幕牆）、樓梯的梯段與平台（跟著樓梯）、
    主體被保留的構件（例如保留的牆上的門窗，跟著主體留下）。"""
    ids = []
    for x in FilteredElementCollector(doc).WhereElementIsNotElementType():
        cat = x.Category
        if cat is None or x.ViewSpecific or x.GroupId != ElementId.InvalidElementId:
            continue
        k = eid(x)
        if k in keep or host_eid(x) in keep:
            continue
        if cat.Id == ElementId(BuiltInCategory.OST_IOSModelGroups) or (is_compared(x) and not is_in_place(x)):
            ids.append(x.Id)
    return ids


def rebuild_signature(doc, e):
    """重建前後比對用，跟批改工具讀資料的方式一致：
    - 線型構件（牆、梁）：兩個端點，以及批改工具的位置容許誤差
    - 點型族群（門窗、柱、家具）：定位點、旋轉角；柱另外看外框中心高度與高度（批改工具用它算柱的高度）
    - 其他（樓板、樓梯、欄杆、內建族群…）：外框中心與尺寸
    回傳 (類別, 類型名稱, 種類, 數值)"""
    cat = e.Category.Name if e.Category is not None else u""
    tname = type_name(doc, e)
    bb = e.get_BoundingBox(None)
    box = None
    if bb is not None:
        box = ((bb.Min.X + bb.Max.X) / 2 / MM, (bb.Min.Y + bb.Max.Y) / 2 / MM, (bb.Min.Z + bb.Max.Z) / 2 / MM,
               (bb.Max.X - bb.Min.X) / MM, (bb.Max.Y - bb.Min.Y) / MM, (bb.Max.Z - bb.Min.Z) / MM)
    loc = e.Location
    if not is_in_place(e) and isinstance(loc, LocationCurve):
        c = loc.Curve
        p0, p1 = c.GetEndPoint(0), c.GetEndPoint(1)
        return (cat, tname, "curve", ((p0.X / MM, p0.Y / MM, p0.Z / MM), (p1.X / MM, p1.Y / MM, p1.Z / MM),
                                      float(compare_tolerance_mm(e))))
    if not is_in_place(e) and isinstance(loc, LocationPoint):
        p = loc.Point
        rot = 0.0
        if isinstance(e, FamilyInstance):
            bx = e.GetTotalTransform().BasisX
            rot = math.degrees(math.atan2(bx.Y, bx.X))
        is_col = e.Category is not None and e.Category.Id == ElementId(BuiltInCategory.OST_StructuralColumns)
        zc, h = (box[2], box[5]) if (is_col and box) else (0.0, 0.0)
        return (cat, tname, "point", (p.X / MM, p.Y / MM, p.Z / MM, rot, zc, h))
    return (cat, tname, "shape" if is_in_place(e) else "box", box)


def curve_close(va, vb):
    """線型構件：在同一直線上（兩端側向偏移、高度差都在 10mm 內），
    長度可以因為端點接合（例如梁接柱）稍微變長變短，但中點的移動要在批改工具容許誤差以內
    （批改工具比線型構件看的是中點，沿軸只是長度改變不算錯；這裡用它容許誤差的 3/4，留一點餘裕）。"""
    (a0, a1, tol), (b0, b1) = va, vb[:2]
    ux, uy, uz = a1[0] - a0[0], a1[1] - a0[1], a1[2] - a0[2]
    length = math.sqrt(ux * ux + uy * uy + uz * uz)
    if length < 1e-6:
        return all(abs(x - y) <= REBUILD_POS_TOL for x, y in zip(a0, b0))
    ux, uy, uz = ux / length, uy / length, uz / length

    def lateral(p):
        dx, dy, dz = p[0] - a0[0], p[1] - a0[1], p[2] - a0[2]
        along = dx * ux + dy * uy + dz * uz
        return math.sqrt(max(0.0, dx * dx + dy * dy + dz * dz - along * along))

    if lateral(b0) > REBUILD_POS_TOL or lateral(b1) > REBUILD_POS_TOL:
        return False
    ma = [(x + y) / 2 for x, y in zip(a0, a1)]
    mb = [(x + y) / 2 for x, y in zip(b0, b1)]
    shift = math.sqrt(sum((x - y) ** 2 for x, y in zip(ma, mb)))
    return shift <= max(REBUILD_POS_TOL, tol * 0.75)


def sig_close(a, b):
    """兩個簽名是否相同（在容許誤差內），不同時回傳原因。"""
    if a[2] != b[2]:
        return False, u"種類不同"
    va, vb = a[3], b[3]
    if va is None or vb is None:
        return (va is None and vb is None), u"外框不見"

    def near(p, q, tol):
        return all(abs(x - y) <= tol for x, y in zip(p, q))

    if a[2] == "curve":
        return curve_close(va, vb) or curve_close((va[1], va[0], va[2]), vb), u"端點不同"
    if a[2] == "point":
        if not near(va[:3], vb[:3], REBUILD_POS_TOL):
            return False, u"定位點不同"
        d = abs((va[3] - vb[3] + 180.0) % 360.0 - 180.0)
        if d > REBUILD_ANGLE_TOL:
            return False, u"旋轉角不同"
        if abs(va[4] - vb[4]) > REBUILD_POS_TOL or abs(va[5] - vb[5]) > REBUILD_POS_TOL:
            return False, u"柱高度不同"
        return True, u""
    tol = REBUILD_SHAPE_TOL if a[2] == "shape" else REBUILD_BOX_TOL
    return near(va, vb, tol), (u"外形或位置不同" if a[2] == "shape" else u"外框不同")


def sig_text(s):
    v = s[3]
    if v is None:
        return u"（沒有外框）"
    if s[2] == "curve":
        return u"端點 (%.0f, %.0f, %.0f)～(%.0f, %.0f, %.0f)" % (tuple(v[0]) + tuple(v[1]))
    if s[2] == "point":
        return u"點 (%.0f, %.0f, %.0f) 角度 %.1f° 柱中心Z %.0f 柱高 %.0f" % tuple(v)
    return u"外框中心 (%.0f, %.0f, %.0f) 尺寸 %.0f×%.0f×%.0f" % tuple(v)


def compared_signatures(doc):
    sigs = {}
    for x in FilteredElementCollector(doc).WhereElementIsNotElementType():
        if is_compared(x):
            sigs[eid(x)] = rebuild_signature(doc, x)
    return sigs


def sig_pos(s):
    """排序用的大約位置。"""
    v = s[3]
    if v is None:
        return (0.0, 0.0, 0.0)
    if s[2] == "curve":
        return v[0]
    return v[:3]


def match_rebuilt(before, after):
    """重建前後一一對應：同類別、同類型，而且簽名相同。
    回傳 (重建前找不到對應的 [(id, 簽名, 最接近的新簽名, 原因)], 重建後多出來的 [(id, 簽名)])。"""
    def bucket(sigs):
        b = {}
        for k, s in sigs.items():
            b.setdefault((s[0], s[1]), []).append((k, s))
        return b

    def dist(s, s2):
        p, q = sig_pos(s), sig_pos(s2)
        return sum((x - y) ** 2 for x, y in zip(p, q))

    old_b, new_b = bucket(before), bucket(after)
    missing, extra = [], []
    for key, olds in old_b.items():
        news = new_b.pop(key, [])
        used = [False] * len(news)
        # 沒重建的（同一個 Id）先配對自己
        index = dict((k2, j) for j, (k2, s2) in enumerate(news))
        rest = []
        for k, s in olds:
            j = index.get(k)
            if j is not None and sig_close(s, news[j][1])[0]:
                used[j] = True
            else:
                rest.append((k, s))
        for k, s in rest:
            hit = -1
            for j, (k2, s2) in enumerate(news):
                if not used[j] and sig_close(s, s2)[0]:
                    hit = j
                    break
            if hit >= 0:
                used[hit] = True
                continue
            # 找不到：記下最接近的那一個和差在哪裡，方便找原因
            cands = [news[j] for j in range(len(news)) if not used[j]]
            near = min(cands, key=lambda ks: dist(s, ks[1])) if cands else None
            why = sig_close(s, near[1])[1] if near else u"重建後沒有同類型的構件"
            missing.append((k, s, near[1] if near else None, why))
        extra.extend(news[j] for j in range(len(news)) if not used[j])
    for news in new_b.values():
        extra.extend(news)
    return missing, extra


def log_mismatch(name, rnd, missing, extra):
    """寫進「重建核對.csv」，並在輸出視窗依類別統計。"""
    for k, s, near, why in missing:
        REBUILD_LOG.append([name, unicode(rnd), u"重建後找不到", s[0], s[1], unicode(k), why,  # noqa: F821
                            sig_text(s), sig_text(near) if near else u""])
    for k, s in extra:
        REBUILD_LOG.append([name, unicode(rnd), u"重建後多出來", s[0], s[1], unicode(k), u"", u"", sig_text(s)])  # noqa: F821
    counts = {}
    for k, s, near, why in missing:
        key = u"%s / %s：%s" % (s[0], s[1], why)
        counts[key] = counts.get(key, 0) + 1
    for k, s in extra:
        key = u"%s / %s：重建後多出來" % (s[0], s[1])
        counts[key] = counts.get(key, 0) + 1
    for key, n in sorted(counts.items(), key=lambda kv: -kv[1])[:12]:
        print(u"    %s ×%d" % (key, n))


def expand_keep(doc, keep, missing, targets):
    """上一輪對不上的構件：重建過的就改成保留原構件，連同跟它綁在一起的構件；
    本來就沒重建卻變了的（被旁邊重建的構件影響），把碰到它、跟它綁在一起的構件都保留。
    回傳新增保留的數量。"""
    added = set()
    for k, s, near, why in missing:
        x = doc.GetElement(ElementId(k))
        if x is None:
            continue
        if k in targets:
            added.add(k)
            added |= related_ids(doc, x)
        else:
            added |= related_ids(doc, x)
            added |= touching_ids(doc, x)
    added -= keep
    keep |= added
    return len(added)


def rebuild_all(doc, name, rng):
    """把要重建的構件（順序打亂）一次複製到原位，再刪掉原本的：新構件的 UniqueId、元件 Id 全部換新。
    一次複製全部，構件之間的關係（門窗在牆上、牆頂附著樓板、梁接柱、欄杆在樓梯上）才會跟著對應到新構件。
    重建後逐一核對類別、類型、位置、角度、外框：
    有對不上的就整個回復，把那些構件（和跟它們綁在一起的）改成保留原構件，再試一輪，最多 REBUILD_ROUNDS 輪。
    保留的構件只占一小部分，不會讓抄襲檢查的「相同構件」判成拿標準答案檔修改。
    回傳要附在答案表說明後面的文字。"""
    before = compared_signatures(doc)
    keep = initial_keep(doc)
    total = 0
    for rnd in range(1, REBUILD_ROUNDS + 1):
        ids = rebuild_targets(doc, keep)
        if not ids:
            return u"（未重建：沒有可重建的構件）"
        t = Transaction(doc, u"重建全部構件")
        pre = SwallowWarnings()
        fho = t.GetFailureHandlingOptions()
        fho.SetFailuresPreprocessor(pre)
        t.SetFailureHandlingOptions(fho)
        t.Start()
        try:
            for i in ids:   # 釘選的構件不能刪，先解除（新構件不會被釘選，批改不看這個）
                x = doc.GetElement(i)
                if x is not None and x.Pinned:
                    x.Pinned = False
            rng.shuffle(ids)   # 打亂順序：新構件的元件 Id 不會照原本的建立順序排
            lst = List[ElementId](ids)
            ElementTransformUtils.CopyElements(doc, lst, XYZ(0, 0, 0))
            doc.Regenerate()
            doc.Delete(lst)    # 依附在原構件上的（例如原本的門窗）會一起刪掉
            doc.Regenerate()
        except Exception as ex:
            if t.HasStarted() and not t.HasEnded():
                t.RollBack()
            output.print_md(u"⚠️ **%s** 重建失敗，保留原構件：%s" % (name, ex))
            return u"（⚠ 重建失敗、保留原構件：%s）" % ex

        after = compared_signatures(doc)
        missing, extra = match_rebuilt(before, after)
        if not missing and not extra:
            if t.Commit() != TransactionStatus.Committed:
                msg = u"；".join(pre.errors) or u"交易被回復"
                output.print_md(u"⚠️ **%s** 重建被 Revit 回復，保留原構件：%s" % (name, msg))
                return u"（⚠ 重建被 Revit 回復、保留原構件：%s）" % msg
            kept = len(set(before) & set(after))   # 沒換到身分證的
            return u"（已重建 %d 個構件，UniqueId 全部換新；%d 個保留原構件%s）" % (
                len(after) - kept, kept, u"，第 %d 輪核對通過" % rnd if rnd > 1 else u"")

        t.RollBack()
        total = len(missing) + len(extra)
        print(u"%s：第 %d 輪重建後有 %d 個構件對不上：" % (name, rnd, total))
        log_mismatch(name, rnd, missing, extra)
        added = expand_keep(doc, keep, missing, set(id_int(i) for i in ids))
        if added == 0:
            break
        print(u"    → 改成保留這些構件和相關的共 %d 個，再試一次" % added)

    output.print_md(u"⚠️ **%s** 重建後仍有 %d 個構件對不上，已取消重建（保留原構件；詳細見「重建核對.csv」）" % (name, total))
    return u"（⚠ 重建後仍有 %d 個構件對不上，已取消重建、保留原構件）" % total


def run_variant(open_src, dst, name, op, workshared, rng, rebuild=False):
    doc = open_variant(open_src, workshared)
    try:
        errors = []
        for _ in range(MAX_TRIES):
            recs, err = try_once(doc, name, op, rng)   # rng 會前進，下次會挑到別的構件
            if recs is not None:
                if rebuild:
                    recs[0]["detail"] += rebuild_all(doc, name, rng)
                save_variant(doc, dst, workshared)
                return recs
            if err not in errors:
                errors.append(err)
        raise SkipVariant(u"Revit 拒絕這個修改（試了 %d 次）：%s" % (MAX_TRIES, u" / ".join(errors)))
    finally:
        doc.Close(False)
        if not workshared:
            # 保險：萬一還是產生了備份檔就刪掉，只留下 dst 本身
            stem = os.path.splitext(dst)[0]
            for n in range(1, 10):
                bk = u"%s.%04d.rvt" % (stem, n)
                if os.path.exists(bk):
                    os.remove(bk)


def csv_cell(v):
    s = v if isinstance(v, unicode) else unicode(v)  # noqa: F821 (IronPython 2.7)
    if any(ch in s for ch in u',"\n'):
        s = u'"' + s.replace(u'"', u'""') + u'"'
    return s


def parse_csv(text):
    """簡單的 CSV 解析（支援引號、引號內的逗號與換行）。
    不用 csv 模組：IronPython 2.7 的 csv 讀 unicode 會失敗，之前因此把舊答案表當成空的而覆蓋掉。"""
    rows, row, cell, i, quoted = [], [], [], 0, False
    while i < len(text):
        ch = text[i]
        if quoted:
            if ch == u"\"":
                if i + 1 < len(text) and text[i + 1] == u"\"":
                    cell.append(u"\"")
                    i += 1
                else:
                    quoted = False
            else:
                cell.append(ch)
        elif ch == u"\"":
            quoted = True
        elif ch == u",":
            row.append(u"".join(cell))
            cell = []
        elif ch == u"\n":
            row.append(u"".join(cell))
            rows.append(row)
            row, cell = [], []
        elif ch != u"\r":
            cell.append(ch)
        i += 1
    if cell or row:
        row.append(u"".join(cell))
        rows.append(row)
    return rows


def read_manifest(path):
    """讀取既有答案表（沒有的話回傳空清單），去掉標題列。"""
    if not os.path.exists(path):
        return []
    with io.open(path, "r", encoding="utf-8") as f:
        text = f.read().replace(u"\ufeff", u"")   # 舊版每一列開頭都有 BOM，一併去掉
    return [r for r in parse_csv(text)[1:] if len(r) >= 10]


def write_text_utf8_bom(path, text):
    """一次寫入整份內容（Excel 需要開頭的 BOM 才會用 UTF-8 開啟）。
    不用 utf-8-sig 逐行寫：IronPython 會在每一次 write 前面都加一個 BOM。"""
    with io.open(path, "w", encoding="utf-8") as f:
        f.write(u"\ufeff" + text)


def write_category_stats(open_src, workshared, path):
    """統計標準模型有哪些模型類別、各幾個，以及各錯誤種類可用的構件數。
    用來確認這個模型能測到哪些錯誤（沒有的類別，對應的變體會被跳過）。"""
    doc = open_variant(open_src, workshared)
    try:
        counts = {}
        for e in FilteredElementCollector(doc).WhereElementIsNotElementType():
            cat = e.Category
            if cat is None or cat.CategoryType != CategoryType.Model or e.ViewSpecific:
                continue
            counts[cat.Name] = counts.get(cat.Name, 0) + 1
        kinds = [(k, CAT_LABEL[k], len(candidates(doc, k))) for k in sorted(CANDIDATES)]
    finally:
        doc.Close(False)

    lines = [u"模型類別,數量"]
    lines += [u"%s,%d" % (csv_cell(name), n) for name, n in sorted(counts.items(), key=lambda kv: -kv[1])]
    lines += [u"", u"錯誤種類代號,說明,可用構件數"]
    lines += [u"%s,%s,%d" % (k, csv_cell(label), n) for k, label, n in kinds]
    write_text_utf8_bom(path, u"\n".join(lines) + u"\n")

    output.print_md(u"### 標準模型類別統計")
    output.print_md(u"、".join(u"%s %d" % kv for kv in sorted(counts.items(), key=lambda kv: -kv[1])))
    output.print_md(u"可用構件數：" + u"、".join(u"%s %d" % (label, n) for _, label, n in kinds))


def write_manifest(path, rows):
    # 「預期錯誤數」給批改工具自動驗證用：同一個檔名的各列加總，就是這個模型應該出現的錯誤數
    header = [u"檔名", u"錯誤說明", u"類別", u"元件ID", u"樓層", u"原X(mm)", u"原Y(mm)", u"原Z(mm)",
              u"改動細節", u"預期批改結果", u"預期錯誤數"]
    lines = [u",".join(header)] + [u",".join(csv_cell(c) for c in r) for r in rows]
    write_text_utf8_bom(path, u"\n".join(lines) + u"\n")


# ---------------------------------------------------------------------------
# 主程式
# ---------------------------------------------------------------------------

def main():
    src = forms.pick_file(file_ext="rvt", title=u"選擇標準模型（完整、正確的 .rvt）")
    if not src:
        return
    mode = forms.alert(
        u"要不要「重建全部構件」？",
        sub_msg=u"重建：每個模型改完錯誤後，把所有構件複製到原位、再刪掉原本的，UniqueId 全部換新，"
                u"像學生自己從頭建的模型；抄襲檢查的「相同構件」不會再判成拿標準答案檔修改。\n"
                u"錯誤和不重建版完全一樣，兩份一起匯入可以測試「共同錯誤」能不能抓到抄襲。\n\n"
                u"不重建：跟以前一樣（UniqueId 和標準模型相同）。",
        title=u"產生錯誤模型",
        options=[u"重建全部構件（模擬學生自己建模）", u"不重建（跟以前一樣）"])
    if not mode:
        return
    rebuild = mode.startswith(u"重建")
    default_out = os.path.join(os.path.dirname(src), u"錯誤模型_重建" if rebuild else u"錯誤模型")
    out_dir = forms.pick_folder(title=u"選擇輸出資料夾（取消則存到：%s）" % default_out) or default_out
    if not os.path.isdir(out_dir):
        os.makedirs(out_dir)

    names = [n for n, _ in VARIANTS]
    chosen = forms.SelectFromList.show(names, title=u"要產生哪些錯誤模型？",
                                       multiselect=True, button_name=u"開始產生")
    if not chosen:
        return
    todo = [(n, op) for n, op in VARIANTS if n in chosen]

    open_paths = [d.PathName for d in app.Documents]
    workshared = BasicFileInfo.Extract(src).IsWorkshared
    if workshared and any(os.path.normcase(p) == os.path.normcase(src) for p in open_paths):
        forms.alert(u"標準模型是工作共用檔，而且目前已經開著。\n請先關閉它（或開別的檔案）再執行。")
        return

    base = os.path.splitext(os.path.basename(src))[0]
    rows, skipped = [], []

    # 非工作共用：先把標準模型複製到暫存資料夾，每個變體都開這份複本、另存成新檔，
    # 複本本身從不存檔，所以原檔和複本都不會被改到，也不會產生備份檔
    if workshared:
        open_src, tmp_src = src, None
    else:
        tmp_src = os.path.join(tempfile.gettempdir(), u"bimgrading_src_%d.rvt" % int(time.time()))
        shutil.copyfile(src, tmp_src)
        open_src = tmp_src

    try:
        write_category_stats(open_src, workshared, os.path.join(out_dir, u"%s 類別統計.csv" % base))
        generate(todo, open_src, out_dir, base, workshared, rows, skipped, rebuild)
    finally:
        if tmp_src is not None:
            remove_with_backups(tmp_src)

    made = len(set(r[0] for r in rows))

    # 答案表：保留上次產生、這次沒重做的變體，只更新這次產生的
    manifest = os.path.join(out_dir, u"%s 錯誤模型答案表.csv" % base)
    redone = set(n for n, _ in todo)
    rows = [r for r in read_manifest(manifest) if r[1] not in redone] + rows
    rows.sort(key=lambda r: r[1])
    write_manifest(manifest, rows)

    if REBUILD_LOG:
        log_path = os.path.join(out_dir, u"%s 重建核對.csv" % base)
        header = [u"變體", u"輪次", u"狀況", u"類別", u"類型", u"元件ID", u"差在哪裡", u"重建前", u"重建後（最接近的）"]
        # 跟答案表一樣用 \n：Windows 的文字模式寫檔會自動轉成 \r\n（寫 \r\n 會變成多一個空白列）
        write_text_utf8_bom(log_path, u"\n".join(u",".join(csv_cell(c) for c in r)
                                                  for r in [header] + REBUILD_LOG) + u"\n")

    msg = u"完成：產生 %d 個模型\n輸出資料夾：%s\n答案表：%s（共 %d 筆）" % (
        made, out_dir, os.path.basename(manifest), len(rows))
    if skipped:
        msg += u"\n\n跳過 %d 個：\n" % len(skipped) + u"\n".join(u"・%s：%s" % s for s in skipped)
    forms.alert(msg)


def student_file_name(base, name):
    """測試學生的檔名：學號（標準模型學號的前段 + 變體編號加 1）+ XXX + 錯誤資訊（去掉編號）。
    例如標準模型「B11105137 黃晴」、變體「04_柱位置偏移300」→「B11105005 XXX 柱位置偏移300」。"""
    num, _, desc = name.partition(u"_")
    sid = base.split()[0]
    prefix = sid[:-3] if len(sid) > 3 and sid[-3:].isdigit() else sid
    return u"%s%03d XXX %s" % (prefix, int(num) + 1, desc)


def generate(todo, open_src, out_dir, base, workshared, rows, skipped, rebuild=False):
    with forms.ProgressBar(title=u"產生錯誤模型 {value}/{max_value}", cancellable=True) as pb:
        for i, (name, op) in enumerate(todo):
            if pb.cancelled:
                break
            pb.update_progress(i, len(todo))
            # 每個變體用各自的種子（依名稱開頭的編號）：單獨重跑、或清單順序調整，都會得到同樣結果
            rng = random.Random(SEED + int(name.split(u"_")[0]))
            dst = os.path.join(out_dir, student_file_name(base, name) + u".rvt")
            try:
                recs = run_variant(open_src, dst, name, op, workshared, rng, rebuild)
                for r in recs:
                    rows.append([os.path.basename(dst), name, r["cat"], r["id"], r["level"],
                                 u"%.0f" % r["x"], u"%.0f" % r["y"], u"%.0f" % r["z"],
                                 r["detail"], r["expect"], unicode(r.get("n", 1))])  # noqa: F821
                output.print_md(u"✅ **%s** — %s" % (name, u"；".join(r["detail"] for r in recs)))
            except SkipVariant as ex:
                skipped.append((name, unicode(ex)))  # noqa: F821
                output.print_md(u"⏭️ **%s** 跳過：%s" % (name, ex))
                remove_with_backups(dst)   # 別留下上次產生、與答案表不符的舊檔
            except Exception as ex:
                skipped.append((name, unicode(ex)))  # noqa: F821
                output.print_md(u"❌ **%s** 失敗：%s" % (name, ex))
                print(traceback.format_exc())
                remove_with_backups(dst)
        pb.update_progress(len(todo), len(todo))


main()
