using System;

namespace RevitGradingTool
{
    // 吐槽式錯誤文案：讓學生看報告時比較有印象（計畫書的加分功能）。
    // 只產生一句額外的話，不改動 CompareError.Detail（正式說明），所以不影響比對與自動驗證。
    // 同一個錯誤每次都挑同一句（依元件 Id 決定），報告重新匯出時文字不會變來變去。
    public static class ErrorRoast
    {
        public static string For(CompareError e)
        {
            if (e == null) return "";
            string cat = string.IsNullOrEmpty(e.Category) ? "構件" : e.Category;
            string kind = Kind(e);
            string detail = e.Detail ?? "";

            switch (e.Type)
            {
                case ErrorType.Missing:
                    return Pick(e, MissingLines(kind, cat));

                case ErrorType.Extra:
                    return Pick(e, ExtraLines(kind, cat));

                case ErrorType.WrongRotation:
                    return Pick(e, RotationLines(kind, cat));

                case ErrorType.WrongPosition:
                    return PositionLine(e, kind, cat);

                default:
                    return Pick(e, AttrLines(kind, cat, detail));
            }
        }

        // 整份作業的總評
        public static string Overall(int errorCount)
        {
            if (errorCount == 0) return "零錯誤！這份模型可以直接拿去施工了。";
            if (errorCount <= 3) return "只差一點點，細心修完就是滿分。";
            if (errorCount <= 10) return "有幾個小狀況，照著清單一個一個修吧。";
            if (errorCount <= 30) return "錯誤有點多，建議泡杯咖啡慢慢改。";
            return "這份模型需要一點愛，先從缺少的構件開始補起吧。";
        }

        // 樓層高程錯誤（LevelCheck 產生）
        private static bool IsLevelError(string detail) => detail.StartsWith("【樓層】");

        private static string[] MissingLines(string kind, string cat)
        {
            switch (kind)
            {
                case "column": return new[] { "這根柱子人間蒸發了，上面的樓板現在很緊張。", "柱子去哪了？結構技師已經在路上了。" };
                case "beam": return new[] { "這根梁請假沒來，樓板只好自己撐著。", "梁不見了，力要往哪裡傳呢？" };
                case "wall": return new[] { "這面牆不見了，隔壁鄰居打招呼更方便了。", "牆呢？說好的隱私呢？" };
                case "floor": return new[] { "樓板消失了，上樓請小心腳下。", "這一塊樓板不見了，樓下的人可以直接看到天空。" };
                case "door": return new[] { "門不見了，大家只能穿牆進出了。", "少了一扇門，這個房間只能用傳送的。" };
                case "window": return new[] { "窗戶不見了，這個房間從此與世隔絕。", "少了一扇窗，採光表示很失望。" };
                case "stair": return new[] { "樓梯不見了，上樓只能靠攀岩。", "整座樓梯消失了，電梯表示壓力很大。" };
                case "railing": return new[] { "欄杆不見了，安全感也跟著不見了。", "扶手消失了，走樓梯請抓緊自己。" };
                case "plumbing": return new[] { "這個衛浴設備不見了，這間廁所只剩回憶。", "說好的馬桶呢？這間廁所很考驗意志力。" };
                case "equipment": return new[] { "這件設備不見了，室內設計師正在找它。", "設備人間蒸發了，記得把它放回去。" };
                case "generic": return new[] { "造型構件不見了，立面少了點個性。", "這個造型不見了，建築師會傷心的。" };
                default: return new[] { "這個【" + cat + "】人間蒸發了，標準模型裡明明有它。", "【" + cat + "】去哪裡了？請把它找回來。" };
            }
        }

        private static string[] ExtraLines(string kind, string cat)
        {
            switch (kind)
            {
                case "column": return new[] { "多了一根柱子，是怕房子不夠穩嗎？", "這根柱子是自己長出來的嗎？標準模型沒有它。" };
                case "beam": return new[] { "多了一根梁，結構技師沒有訂這根喔。", "這根梁是買一送一的嗎？" };
                case "wall": return new[] { "多了一面牆，房間突然變小了。", "這面牆是哪裡來的？標準模型沒有它。" };
                case "floor": return new[] { "多了一塊樓板，是要加蓋夾層嗎？", "這塊樓板不在設計圖上喔。" };
                case "door": return new[] { "多了一扇門，是任意門嗎？", "這扇門通往哪裡？標準模型沒有它。" };
                case "window": return new[] { "多開了一扇窗，通風是很好啦…", "這扇窗是自己開的嗎？標準模型沒有它。" };
                case "stair": return new[] { "多了一座樓梯，是要通往哪個次元？", "樓梯變兩座了，選擇困難症要發作了。" };
                case "railing": return new[] { "多了一段欄杆，安全過頭了。", "這段扶手不在設計裡喔。" };
                case "plumbing": return new[] { "多了一個衛浴設備，這間廁所準備開派對？", "馬桶買一送一？標準模型只要一個。" };
                case "equipment": return new[] { "多了一件設備，空間有點擠了。", "這件設備是加購的嗎？標準模型沒有它。" };
                case "generic": return new[] { "多了一個造型構件，立面太熱鬧了。", "這個造型是即興發揮嗎？" };
                default: return new[] { "多出一個【" + cat + "】，買一送一嗎？標準模型沒有它喔。", "這個【" + cat + "】是自己跑出來的嗎？" };
            }
        }

        private static string[] RotationLines(string kind, string cat)
        {
            switch (kind)
            {
                case "plumbing": return new[] { "馬桶轉錯方向了，使用時要面壁思過。", "衛浴設備轉了個身，背對大家了。" };
                case "stair": return new[] { "樓梯方向轉錯了，上樓可能會走進牆裡。", "樓梯轉了個彎，跟設計圖不一樣。" };
                case "column": return new[] { "柱子轉了個方向，長邊和短邊對調了。", "柱子跳了一段華爾滋，方向不對喔。" };
                case "door": return new[] { "門轉錯方向了，開門會撞到東西。" };
                case "window": return new[] { "窗戶轉錯方向了，風景也跟著換了。" };
                default: return new[] { "【" + cat + "】轉了個方向，它是在跳舞嗎？", "【" + cat + "】的方向不對，請轉回來。" };
            }
        }

        private static string[] AttrLines(string kind, string cat, string detail)
        {
            if (IsLevelError(detail))
                return new[] { "樓層高程畫錯了，整層樓都跟著搬家。", "這一層的高度跟設計不一樣，樓梯可能會走不到。" };
            if (detail.Contains("翻轉"))
                return kind == "window"
                    ? new[] { "窗戶裝反了，內外顛倒囉。" }
                    : new[] { "門開反了，進門前請先敲敲看。", "門的開向相反，推門的人會撞到拉門的人。" };
            if (detail.Contains("材質"))
                return new[] { "材質選錯了，看起來很像，摸起來不是。", "【" + cat + "】換了一件衣服，但不是指定的那件。" };
            if (detail.Contains("牆高"))
                return new[] { "牆的高度不對，天花板要重新量了。" };
            if (detail.Contains("級高") || detail.Contains("級深") || detail.Contains("階數"))
                return new[] { "樓梯的級高級深不對，走起來可能會絆倒。", "這座樓梯的節奏怪怪的，請對照規範調整。" };
            if (detail.Contains("扶手高度"))
                return new[] { "扶手高度不對，靠上去要小心。" };

            switch (kind)
            {
                case "column": return new[] { "柱子的尺寸不對，是偷偷減肥還是增胖了？", "柱子換了尺寸，結構計算可能會哭。" };
                case "beam": return new[] { "梁的斷面不對，結構計算可能會哭。", "梁的尺寸跟設計不一樣喔。" };
                case "wall": return new[] { "牆的類型不對，看起來是同一面牆，其實不是。", "這面牆換了類型，厚度跟設計不一樣。" };
                case "floor": return new[] { "樓板的類型不對，厚度跟設計不一樣。" };
                case "door": return new[] { "門的規格不對，家具可能搬不進來。" };
                case "window": return new[] { "窗戶的規格不對，窗簾要重買了。" };
                case "stair": return new[] { "樓梯的設定跟設計不一樣，請再檢查一次。" };
                case "railing": return new[] { "扶手的類型不對，請換回指定的類型。" };
                case "plumbing": return new[] { "衛浴設備的型號不對，業主會來客訴。" };
                case "generic": return new[] { "造型的形狀跟設計不一樣，建築師會注意到的。" };
                default: return new[] { "【" + cat + "】長得跟標準不一樣，是不是拿錯類型了？" };
            }
        }

        // 位置偏移：只差高度時說高度，否則說水平距離
        private static string PositionLine(CompareError e, string kind, string cat)
        {
            double dx = e.StudentX - e.X;
            double dy = e.StudentY - e.Y;
            double dz = e.StudentZ - e.Z;
            double horizontal = Math.Sqrt(dx * dx + dy * dy);

            if (horizontal < ComparisonEngine.HeightOnlyHorizontalTol && Math.Abs(dz) >= 1.0)   // 跟錯誤說明的「標高不同」同一個標準
            {
                string dir = dz > 0 ? "高了" : "低了";
                return "【" + cat + "】" + dir + "約 " + Math.Round(Math.Abs(dz)) + " mm，是踩到增高墊了嗎？";
            }

            double dist = Math.Round(Math.Sqrt(horizontal * horizontal + dz * dz));
            switch (kind)
            {
                case "plumbing": return "馬桶搬家了，離原位約 " + dist + " mm，水管接不到囉。";
                case "stair": return "樓梯離家出走了約 " + dist + " mm，上下樓會對不齊。";
                case "column": return "柱子偷偷移動了約 " + dist + " mm，跟軸線對不上了。";
                default: return "【" + cat + "】離家出走了約 " + dist + " mm，請把它帶回原位。";
            }
        }

        // 依類別代碼（不受 Revit 介面語言影響）分類，沒有代碼時用中文類別名稱判斷
        private static string Kind(CompareError e)
        {
            string key = e.CategoryKey ?? "";
            string cat = e.Category ?? "";

            if (key == "OST_StructuralColumns" || key == "OST_Columns" || cat.Contains("柱")) return "column";
            if (key == "OST_StructuralFraming" || cat.Contains("構架") || cat.Contains("梁") || cat.Contains("樑")) return "beam";
            if (key == "OST_Walls" || cat == "牆") return "wall";
            if (key == "OST_Floors" || cat.Contains("樓板")) return "floor";
            if (key == "OST_Doors" || cat == "門") return "door";
            if (key == "OST_Windows" || cat == "窗") return "window";
            if (key.StartsWith("OST_StairsRailing") || cat.Contains("欄杆") || cat.Contains("扶手")) return "railing";
            if (key == "OST_Stairs" || cat.Contains("樓梯")) return "stair";
            if (key == "OST_PlumbingFixtures" || cat.Contains("衛工") || cat.Contains("衛浴")) return "plumbing";
            if (key == "OST_SpecialityEquipment" || key == "OST_Furniture" || key == "OST_Casework" ||
                cat.Contains("設備") || cat.Contains("家具") || cat.Contains("櫥櫃")) return "equipment";
            if (key == "OST_GenericModel" || cat.Contains("一般模型")) return "generic";
            return "other";
        }

        private static string Pick(CompareError e, string[] lines)
        {
            if (lines == null || lines.Length == 0) return "";
            long seed = e.StdElementId * 31 + e.StuElementId + (int)e.Type;
            int index = (int)(((seed % lines.Length) + lines.Length) % lines.Length);
            return lines[index];
        }
    }
}
