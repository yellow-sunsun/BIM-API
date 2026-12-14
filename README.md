# BIM 作業批改系統

Revit 插件，讓助教自動比對學生模型與標準模型的差異，並在 Revit 中即時標色錯誤位置。

## 安裝與使用

**批改外掛（Revit 2024／Revit 2026）**

1. 關掉 Revit，用 Visual Studio 2022（17.8 以上）建置 `RevitGradingTool`（Debug）。一次會建出兩個版本：
   - Revit 2024 用：`RevitGradingTool\bin\Debug\RevitGradingTool.dll`
   - Revit 2026 用：`RevitGradingTool\bin\Debug\net8.0-windows\RevitGradingTool.dll`
2. 用哪個版本的 Revit，就雙擊專案根目錄對應的 `安裝到Revit2024.bat` 或 `安裝到Revit2026.bat`（裝給目前的使用者，不需要系統管理員；兩個都裝也可以）
3. 開啟 Revit，第一次跳出「未簽署的增益集」選「永遠載入」
4. 上方「BIM 批改」分頁 →「開啟批改面板」

之後修改程式：先關 Revit 再重新建置即可，不用重裝。電腦沒有裝 Revit 2024 或 2026 時，建置會自動從網路下載對應版本的 Revit API 參考檔（需要網路）。

**錯誤模型產生器（pyRevit）**

1. 安裝 pyRevit（GitHub：pyrevitlabs/pyRevit → Releases → `pyRevit_版本_signed.exe`）
2. Revit 的 pyRevit 分頁 → Settings → Custom Extension Directories 加入 `BIM-API\pyRevit` → Save Settings and Reload
3. 上方「BIMGrading」分頁 → TestTools →「產生錯誤模型」

**助教的設定與紀錄**：都在 `文件\BIM批改系統\`（`評分標準.json`、`容差設定.json`、`載入時間紀錄.csv`）

---

## 開發紀錄

### 第一次測試
- 新增 `Class1.cs`
- 功能：讀取柱座標
<img width="862" height="475" alt="image1" src="https://github.com/user-attachments/assets/95e57fc8-ef3e-4bf1-b05f-d3a301c3fd24" />

### 第二次測試
- 修改 `Class1.cs`
- 安裝 NuGet 套件（Newtonsoft.Json）
- 功能：輸出模型元件參數為 JSON 檔案
- 輸出檔案：`輸出模型元件參數.json`
<img width="1917" height="1053" alt="image2" src="https://github.com/user-attachments/assets/38d98c07-4aac-479e-bb4c-ee86bfa9c511" />

### 第三次測試
- 新增 `ComparisonEngine.cs`、`CompareCommand.cs`
- 功能：比對標準模型與學生模型
- 步驟：

  **1. 開啟兩個模型，Add-In Manager → 各執行 `ExportSnapshot` ，產出2個 JSON (檔案名稱: BIM範例模型(標準)_snapshot.json、BIM範例模型(學生-少一根柱)_snapshot.json)**
  
  **2. Add-In Manager → 再執行 `CompareCommand`，選擇兩個 JSON 進行比對**
  
<img width="1917" height="1125" alt="image3" src="https://github.com/user-attachments/assets/46b4caf5-d03f-4e8a-9596-3d96065540f9" />

### 第四次測試
- 新增 `TaPanel.cs`、`TaPanelCommand.cs`
- 功能：助教側邊欄 UI，顯示學生清單與錯誤詳細
- 步驟：

  **1. 準備測試模型（1個標準答案 & 3位學生）**
  
  <img width="295" height="132" alt="image4" src="https://github.com/user-attachments/assets/77356907-7ef8-4e88-8d8e-50f2e803cac8" />

  **2. 依序開啟每個 .rvt 檔案，各跑一次 `ExportSnapshot`，產出 4 個 JSON**
  
  <img width="396" height="136" alt="image5" src="https://github.com/user-attachments/assets/c51d894e-16e6-4e7b-ab9f-5a51e85c4d49" />

  **3. Add-In Manager → 執行 `TaPanelCommand`，載入標準答案與學生答案（JSON）**
  
  <img width="392" height="575" alt="image6" src="https://github.com/user-attachments/assets/8de9f5a7-4a70-49e7-b943-df219f49fd4f" />
  
- 顯示結果:

<img width="464" height="522" alt="image7" src="https://github.com/user-attachments/assets/f497497a-5fa0-4131-a36c-7f89144b9759" />
<img width="464" height="520" alt="image8" src="https://github.com/user-attachments/assets/f4129062-ce5c-4e0f-86e1-2766586895e9" />

### 第五次測試
- 新增 `HighlightManager.cs`、`ExcelExporter.cs`、`HighlightEvent.cs`
- 修改 `TaPanelCommand.cs`、`TaPanel.cs`
- 功能：在模型上三色標色錯誤位置、匯出 CSV 報告
- 在模型上標色
<img width="1917" height="1037" alt="image9" src="https://github.com/user-attachments/assets/dee07e1c-87e8-4359-a7a4-d29e2eeae8fb" />
<img width="1917" height="1080" alt="image10" src="https://github.com/user-attachments/assets/7b1b7eb5-5050-480a-bc13-8732cf2ff8a4" />

- 匯出excel
<img width="1746" height="416" alt="image11" src="https://github.com/user-attachments/assets/9ea8cf13-491e-4e9c-91b1-90cc260f4383" />

- 輸出檔案：`BIM作業批改報告.csv`

### 第六次測試: debug
- 問題 1：按鈕文字顯示「?」

<img width="245" height="289" alt="Image" src="https://github.com/user-attachments/assets/2a1348fc-0ff4-40f8-aa3a-45714066cd09" /> ➡️ 
<img width="268" height="289" alt="Image" src="https://github.com/user-attachments/assets/fa9a5705-096a-4892-99ec-1b023b48d4b0" />

- 問題 2：批次產生所有學生 JSON，不用每個學生都Add-In -> ExportSnapshot

    新增 `BatchExportCommand.cs`

    修改 `Class1.cs`

    Add-In Manager → 執行 `BatchExportCommand`，一次選擇所有學生.rvt檔

<img width="395" height="369" alt="Image" src="https://github.com/user-attachments/assets/97171669-76b9-42ce-acf5-e66ffac693d5" />
<img width="390" height="369" alt="Image" src="https://github.com/user-attachments/assets/de5ea6f7-6db2-4415-88e4-67f32842b60f" />

<img width="665" alt="Image" src="https://github.com/user-attachments/assets/2bf46e35-0694-4fbf-8c5d-b68b58d59e44" />

Add-In Manager → 執行 `TaPanelCommand`

<img width="865" height="455" alt="Image" src="https://github.com/user-attachments/assets/2f5a2aa5-fdc6-407e-a5d5-58cea5bd77a1" />

- 問題 3：切換學生時清除前一位標色

    看學生一檔案後想看學生二，錯誤會疊加

<img width="155" height="149" alt="Image" src="https://github.com/user-attachments/assets/7e7cb58c-b87d-4767-a353-a527f4071f1a" />

修改 `HighlightEvent.cs`

<img width="865" height="552" alt="Image" src="https://github.com/user-attachments/assets/5ad7a630-a2f5-4ec0-8312-b2168b9eec45" />

- 問題 4：學生多餘構建沒有顯示出來，用箭頭指出多餘位置
    修改 `HighlightManager.cs`

<img width="331" height="255" alt="Image" src="https://github.com/user-attachments/assets/ec0be9e7-8a2c-4f2b-a907-84240471de26" />
<img width="458" height="249" alt="Image" src="https://github.com/user-attachments/assets/08d7ed00-0855-4475-b174-7c5507afc5c7" />

學生作業 &nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp; ➡️ &nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp; 老師看到

### 第七次測試
- 問題: 少一個板(學生5)沒顯示出來
<img width="273" height="275" alt="Image" src="https://github.com/user-attachments/assets/ec85ef15-c1da-4c93-8a96-24ad46b90cb9" />
<img width="523" height="271" alt="Image" src="https://github.com/user-attachments/assets/6456980f-fe14-4be6-9df9-b30a7a24b58c" />

學生作業 &nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp; ➡️ &nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp; 老師看到

修改 `HighlightManager.cs`、`HighlightEvent.cs`、`Class1.cs`、`ComparisonEngine.cs`

<img width="529" height="375" alt="Image" src="https://github.com/user-attachments/assets/ec6bdc99-620e-4c93-81cc-5179037717d6" />

- 多測試學生6: 位置偏移不應該被偵測出誤差

  修改`ComparisonEngine.cs`
  
  在 ComparisonEngine.cs 的 Compare 方法最上面加偏移校正
  
<img width="311" height="346" alt="Image" src="https://github.com/user-attachments/assets/08f4eb12-bb48-496e-adcf-3fa1fa01478b" /> ➡️
<img width="333" height="344" alt="Image" src="https://github.com/user-attachments/assets/b2b31c91-d7e9-49cf-832b-bd7880c9583e" />

### 第八次測試

新增3層樓模型測試:

<img width="362" height="662" alt="圖片11111" src="https://github.com/user-attachments/assets/b6d42b9f-b75d-4eff-8a08-9a20fe189051" />

遇到問題:

<img width="382" height="194" alt="圖片2222" src="https://github.com/user-attachments/assets/1904f41d-eaf2-4685-8dca-2b842b631736" />

- 原因： BIM範例模型.rvt 放在同一個資料夾，程式掃到它並開啟，關閉時因為它是當前活動文件而報錯停止。
 
- 解決方法： 關閉時加入判斷，如果是當前活動文件就跳過不關，程式繼續執行其他檔案。

修改:`BatchExportCommand.cs` 

<img width="356" height="522" alt="圖片3333" src="https://github.com/user-attachments/assets/97bb581d-3d73-4acc-8a2d-76f4edb954e1" />


### 第九次測試

- 問題1:學生5少一面牆卻顯示少一個柱子

<img width="201" height="294" alt="圖片1" src="https://github.com/user-attachments/assets/d15b68a6-26bb-48d0-8774-eb20da5ee53d" />  
<img width="400" height="294" alt="圖片2" src="https://github.com/user-attachments/assets/44b02931-7272-46fb-9961-cb7978dc1716" />

`HighlightManager` 在標準模型上找最近的構件時，容差 500mm 太大，找到了附近的柱子而不是牆。
修改`HighlightManager.cs`

<img width="692" height="488" alt="圖片3" src="https://github.com/user-attachments/assets/19053d35-01e8-4c3d-898e-4dc68de048f4" />

- 問題2: 學生7二樓缺柱子，卻顯示在一樓

<img width="209" height="320" alt="圖片4" src="https://github.com/user-attachments/assets/60901c84-2715-44ac-9e35-34a0c23364b1" />  
<img width="401" height="320" alt="圖片5" src="https://github.com/user-attachments/assets/56ebdc38-8b75-4f0b-8230-2f5b9b0c2089" />

結構柱的 Z 座標全部都是 0.0

修改`Class1.cs`、`HighlightManager.cs`

<img width="692" height="454" alt="圖片6" src="https://github.com/user-attachments/assets/7818d244-f1e7-4ad2-8240-0fa7e9a65ead" />

- 新增一位錯一堆的學生，測試正常

<img width="692" height="433" alt="圖片7" src="https://github.com/user-attachments/assets/2681789d-7fb4-4190-811f-d11322361cac" />

- 在 `TaPanel.cs` 裡加一個「清除標色」按鈕

修改: `TaPanel.cs`、`TaPanelCommand.cs`

<img width="370" height="349" alt="圖片8" src="https://github.com/user-attachments/assets/3416c508-7e6b-4a68-ac6b-da972d08b06f" />  
<img width="263" height="353" alt="圖片9" src="https://github.com/user-attachments/assets/55a6cc35-1104-473a-af87-09bcf108dc75" />


### 第十次測試

- 旋轉偵測不到錯誤，因為中心座標相同，所以要加入旋轉判斷 (新增學生17測試旋轉)

<img width="247" height="261" alt="圖片10" src="https://github.com/user-attachments/assets/8e18aef6-2f82-40bf-9c3c-75ffd85b4908" />

修改`Class1.cs`、`ComparisonEngine.cs`、`HighlightManager.cs`

<img width="332" height="259" alt="圖片11" src="https://github.com/user-attachments/assets/78f4c797-52e6-4c96-a9e8-40407fedc6d0" />  
<img width="447" height="325" alt="圖片12" src="https://github.com/user-attachments/assets/e86aa7fe-7f92-4682-a211-4becfae85586" />

- 元件偏移也偵測不到 (新增學生18測試偏移)

<img width="251" height="269" alt="圖片13" src="https://github.com/user-attachments/assets/d08d5445-325f-4409-8e18-56269ce54eb4" />

原本設定偏移量在容差範圍內（300mm），所以系統認為是同一根梁 -> 改成100mm

修改`ComparisonEngine.cs`

<img width="647" height="432" alt="圖片14" src="https://github.com/user-attachments/assets/03eb750d-5be7-44aa-afa8-136c54349066" />

偏移修改後偵測為缺少正確元件、多於偏移元件 -> 難懂

統整進黃色裡面，黃色代表旋轉錯誤和偏移錯誤，之後黃色代表其他錯誤，錯哪裡會在說明裡面

邏輯為系統判斷偵測到「缺少」+「多餘」是同類別且距離近時，偵測為偏移

修改`ComparisonEngine.cs`、`HighlightManager.cs`

<img width="662" height="450" alt="圖片15" src="https://github.com/user-attachments/assets/7e3752ee-4725-42fc-8319-41d6c1d5aa1d" />

目前跑18個3層樓的json需要25秒


### 第十次測試: 大工程

要把學生模型也同步顯示出，使用分割螢幕方式，助教才能清楚檢查

1.	助教在面板選學生
  
3.	插件自動開啟該學生的 .rvt
   
5.	兩個視圖並排（標準模型 + 學生模型）
   
7.	同時在兩邊標色：
   
- 標準模型：標出「這裡應該有但學生沒有」（紅色）

- 學生模型：標出「這裡是錯的地方」（對應顏色）

1.	修改 TaPanel.cs
   
在`StudentResult` 加上 .rvt 路徑

3.	修改 `TaPanelCommand.cs`、`HighlightEvent.cs`
   
點標色時自動開啟學生模型並並排視窗

---------------------------------10 thousand years later… -----------------------------------

<img width="692" height="431" alt="圖片1" src="https://github.com/user-attachments/assets/ae751d1b-08c9-477c-9616-8f3e4cbcf615" />

同時顯示助教和學生端，可以確認系統有沒有判斷錯誤

### 第十一次測試: 

- 問題1: 學生端柱子顯示不對

<img width="437" height="297" alt="圖片2" src="https://github.com/user-attachments/assets/1c3eca20-64d3-4f7b-ba61-c6e77c08b7d6" />

修改`ComparisonEngine.cs`、`HighlightEvent.cs`、`HighlightManager.cs`

<img width="692" height="479" alt="圖片3" src="https://github.com/user-attachments/assets/df7c672e-465c-459c-80a8-907b18caa5c6" />

這樣才對 缺少構件是不會顯示出來的

- 希望在學生缺少的地方補上提示「⬇ 此處缺少構件」

修改`HighlightManager.cs`

<img width="692" height="406" alt="圖片4" src="https://github.com/user-attachments/assets/29a38b18-99e9-443b-a5c9-316edd0ea603" />

### 第十二次測試: 

開下一位學生檔案時，自動關閉上一位學生檔案，並且確保不覆蓋到舊有檔案

捨棄所有修改直接關閉

修改`HighlightEvent.cs`

不會開太多分頁，永遠保持2個(標準模型、學生模型)，畫面乾淨!!!

按清除時，也會將除了標準模型外的其他分頁都關掉

### 第十三次測試:

自動左右分割，容易看

原本需要自己兩個檔案切換或手動切換左右分割視圖

<img width="692" height="363" alt="圖片5" src="https://github.com/user-attachments/assets/2acec4af-cd65-4031-96ed-cdfa85926630" />

修改`HighlightEvent.cs`

好難 找不到並排指令…

找到了，是TileViews

<img width="692" height="411" alt="圖片6" src="https://github.com/user-attachments/assets/05fba6be-7ae3-43d9-9981-5a2f7bb45888" />

把老師和學生視圖換邊，老師在左學生在右

修改`HighlightEvent.cs`

開啟學生模型後，先切換回標準模型視圖，再並排，這樣標準模型會在左邊

<img width="692" height="395" alt="圖片7" src="https://github.com/user-attachments/assets/3a3d1cc6-dfb2-460d-a176-4689899a34fb" />

### 第十四次測試:

- 老師畫面篇掉

<img width="692" height="420" alt="圖片8" src="https://github.com/user-attachments/assets/c3e2e887-611d-4d87-a1b4-c3b5cffbcd72" />

修改`HighlightEvent.cs`

切換回標準模型後，視角重置到 3D 預設視角

<img width="692" height="411" alt="圖片9" src="https://github.com/user-attachments/assets/fb74cac6-8c5a-407b-8f37-cefe62f5b633" />

失敗，但手動調整第一位後，後面就置中了，不管他。

- 	Revit、json選擇的介面不一樣，只能選資料夾，不能選特定檔案

<img width="309" height="302" alt="圖片10" src="https://github.com/user-attachments/assets/08045fc5-e600-4405-8f8a-15fea1a6bd17" />  
<img width="369" height="319" alt="圖片11" src="https://github.com/user-attachments/assets/3e547667-b5e4-47b5-9a4d-c3cd3af22228" />

修改`TaPanel.cs`

<img width="465" height="403" alt="圖片12" src="https://github.com/user-attachments/assets/94d8e766-7996-43b6-b6f4-59184950391e" />

### 第十五次測試:選樓層比對

第一步：`TaPanel.cs` 加樓層下拉選單

第二步：`ComparisonEngine.cs` 加樓層篩選

- 遇到問題: 分析 Z 座標時，把每個不同高度的構件都算成一層，閾值 1500mm 太小了，反而把同一層的不同高度構件分成不同層。

修改方法：直接讀取 Revit 構件的「基準約束」樓層名稱

第一步：在`Class1.cs`  ElementSnapshot 加 Level 欄位

第二步：在 ParseDocument 裡讀取樓層

第三步：`TaPanel.cs` 的 AnalyzeFloors 改成從 Level 欄位分析

第四步：`ComparisonEngine.cs`  FilterByFloor 改成用 Level 欄位篩選

<img width="525" height="578" alt="圖片13" src="https://github.com/user-attachments/assets/2dcdf36b-e7f6-42b9-ab9e-7749e81df538" />

- 問題: 學生2改變梁尺寸沒被分類在樓層錯誤裡面

<img width="412" height="326" alt="圖片14" src="https://github.com/user-attachments/assets/ed4bfb79-cdff-40aa-9e5c-b132faab6f1a" />

梁的 Level 都是空字串 ""，表示讀不到梁的樓層。

樓板：全部是 null

修改`class.cs`，把讀取樓層那段換成多個參數嘗試

<img width="692" height="381" alt="圖片15" src="https://github.com/user-attachments/assets/b6d22616-4d5e-4d8c-a9bf-d231e070584e" />

只顯示選取樓層錯誤

### 第十六次測試: 偏移校正改用平均座標

- 問題: `CalcOffset` 直接拿第一根柱來算偏移，但如果學生的第一根柱跟標準模型的第一根柱不是同一根（因為建造順序不同），算出來的偏移就會是錯的。

  解決方法：用所有柱的平均座標來算偏移

  修改`ComparisonEngine.cs`

- 問題: 屋頂層會受建模順序影響。因為沒有柱子，程式會走後備邏輯，直接拿兩邊各自的第一個同類別構件來算偏移，但第一根不是同一根也會算錯

  把後備邏輯也改成平均座標：依「柱 → 梁 → 牆 → 樓板」的順序，找第一個兩邊都有的類別，用這個類別所有構件的平均座標算偏移。

- 第二次修改：少一根或多一根柱，整棟被判錯

  修改方法:

<img width="464" alt="image60.png" src="docs/readme/image60.png" />

### 第十七次測試: 合併 BatchExportCommand 和 TaPanelCommand

將 Add-In Manager 的 `BatchExportCommand` 和 `TaPanelCommand` 合併。

開啟 .rvt 後直接讀出構件資料，放在記憶體裡比對，不會寫出任何 JSON 檔。關掉面板之後這些資料就沒了

<img width="554" alt="image61.png" src="docs/readme/image61.png" />
<img width="262" alt="image62.png" src="docs/readme/image62.png" />

### 第十八次測試: 產生大量錯誤模型

- 安裝 pyRevit（Revit 外掛）

<img width="329" alt="image63.png" src="docs/readme/image63.png" />

- 將路徑加入，產生 BIMGrading

<img width="373" alt="image64.png" src="docs/readme/image64.png" />

爆改所有 bug，然後都忘記 commit

- 選擇樓層範圍時，從 FL1 切回去全部樓層要等很久

  為什麼這麼慢：主要是「配對投票」演算法，每一對柱都要跟所有柱做一次完整比對，柱數一多計算量暴增。選單樓層的構件少，所以還好；「全部樓層」一次比對整棟，大模型就要算好幾分鐘。再加上每次切換樓層，都會把所有學生重新比對一遍。

  解決辦法:

<img width="554" alt="image65.png" src="docs/readme/image65.png" />

- 錯誤說明裡面加上樓層：錯誤在第幾樓

<img width="250" alt="image66.png" src="docs/readme/image66.png" /> <img width="220" alt="image67.png" src="docs/readme/image67.png" />

- 打開直接顯示 3D 圖（原本打開學生會是平面圖）
- 新增「顯示目前錯誤」和「下一個錯誤 ▶」按鈕，容易找到錯誤地方
  - 顯示目前錯誤：兩個模型都會在錯誤周圍加一個剖面框（水平 ±4m、上下約一層樓），把該處切開，所以看得到建築內部；同時放大到那裡並選取該構件。如果還沒標色，會先自動開啟學生模型並標色。
  - 下一個錯誤 ▶：跳到下一個錯誤並放大，到最後一個會再繞回第一個。
  - 錯誤詳細：目前的錯誤會標成灰底，標題會顯示「共 5 個錯誤目前第 2 個」。點一下某個錯誤可以把它設為目前錯誤，點兩下會直接放大過去。

<img width="220" alt="image67.png" src="docs/readme/image67.png" />

- 鏡頭自動轉向：按「顯示目前錯誤」按鈕時，將鏡頭對準錯誤地方，方便觀察

<img width="554" alt="image68.png" src="docs/readme/image68.png" />

<img width="554" alt="image69.png" src="docs/readme/image69.png" />

- 學生26 整棟模型偏移，在 pyRevit 時出錯

<img width="554" alt="image70.png" src="docs/readme/image70.png" />

  問題一

<img width="479" alt="image71.png" src="docs/readme/image71.png" /> <img width="485" alt="image72.png" src="docs/readme/image72.png" />

  問題二

<img width="554" alt="image73.png" src="docs/readme/image73.png" />
<img width="503" alt="image74.png" src="docs/readme/image74.png" />

  問題三

<img width="554" alt="image75.png" src="docs/readme/image75.png" />
<img width="548" alt="image76.png" src="docs/readme/image76.png" />

  問題四

<img width="484" alt="image77.png" src="docs/readme/image77.png" />
<img width="484" alt="image78.png" src="docs/readme/image78.png" />

<img width="357" alt="image79.png" src="docs/readme/image79.png" />

成功啦!!!

### 第十九次測試: 新增所有元件比對（廁所、樓梯…）

新增 34 種錯誤模型 + 3 個隨機（62-64）

<img width="554" alt="image80.png" src="docs/readme/image80.png" />
<img width="330" alt="image81.png" src="docs/readme/image81.png" />
<img width="155" alt="image82.png" src="docs/readme/image82.png" /> <img width="396" alt="image83.png" src="docs/readme/image83.png" />

很重要，改程式判定

<img width="554" alt="image84.png" src="docs/readme/image84.png" />
<img width="554" alt="image85.png" src="docs/readme/image85.png" />

### 第二十次測試: Debug

1. 學生14 牆壁偏移卻顯示 8 個錯誤

<img width="412" alt="image86.png" src="docs/readme/image86.png" />
<img width="431" alt="image87.png" src="docs/readme/image87.png" /> <img width="381" alt="image88.png" src="docs/readme/image88.png" />
<img width="372" alt="image89.png" src="docs/readme/image89.png" /> <img width="554" alt="image90.png" src="docs/readme/image90.png" />

2. 學生26 整棟偏移又錯了

<img width="554" alt="image91.png" src="docs/readme/image91.png" />
<img width="554" alt="image92.png" src="docs/readme/image92.png" />
<img width="554" alt="image93.png" src="docs/readme/image93.png" />

新增：「匯出比對資料（JSON，除錯用）」按鈕，方便修改，之後要刪掉這個功能，要記得!!!!!（第28次測試已刪除）

3. 樓層和構件按鈕改為並排，好看

<img width="203" alt="image94.png" src="docs/readme/image94.png" /> <img width="231" alt="image95.png" src="docs/readme/image95.png" />

4. 第一次打開的模型會打開 3 個視窗

<img width="554" alt="image96.png" src="docs/readme/image96.png" />

原因：開完學生模型後，程式要切回標準模型，這時 Revit 有時會再多開一個標準模型的視窗。

修正：切回後，標準模型和學生模型各自只保留一個 3D 視窗，多出來的都關掉，再並排顯示。

5. 學生37，應該只有 1 個錯誤卻顯示 2 個

<img width="446" alt="image97.png" src="docs/readme/image97.png" />

原因：多出來的那個是「欄杆柱」，位置在 (0, 0, 0)。欄杆柱是欄杆的組成零件，不應該拿出來單獨比對；它的位置也讀不對，所以才會變成一個錯誤。

修正：欄杆的組成零件（欄杆柱、頂部扶手、扶手、支撐、端點等）不再單獨比對，只比對整支欄杆。學生37 現在是 1 個錯誤。

6. 還沒標色就按「顯示目前錯誤」，學生視圖一片空白

<img width="554" alt="image98.png" src="docs/readme/image98.png" />

原因：這時程式要先開啟學生模型，再並排視窗，但並排要等這一步執行完才會生效。結果放大視圖時視窗還沒排好，學生視圖就變成空白。

修正：遇到這種情況，先開模型、並排視窗，等並排完成後再自動執行一次放大。

7. 學生40 少一座樓梯卻顯示 7 個錯誤（樓梯 1 個 + 扶手 1 個 + 欄杆柱 5 個）

<img width="412" alt="image99.png" src="docs/readme/image99.png" />
<img width="554" alt="image100.png" src="docs/readme/image100.png" />

8. 自動驗證，自己找 BUG 很麻煩

之後只要「產生模型 → 匯入」，再跟 AI 說一聲，它就能自己找出判定錯誤的地方並修正，不用再截圖。

<img width="554" alt="image101.png" src="docs/readme/image101.png" />
<img width="226" alt="image102.png" src="docs/readme/image102.png" />

面板下方會顯示「自動驗證：N 位一致、M 位不一致」。跟 AI 說「匯入好了」，它會直接讀 `測試模型\3 (完整模型)\驗證資料\`，自己找出並修正不一致的學生。

<img width="400" alt="image103.png" src="docs/readme/image103.png" />

<img width="441" alt="image104.png" src="docs/readme/image104.png" />

超好用👍

### 第21次測試: 打亂模型順序測試

<img width="554" alt="image105.png" src="docs/readme/image105.png" />

### 第22次測試: 修改小錯誤

「顯示目前錯誤」時，如果剖面切到元件，會顯示不出顏色

修改：切面也顯示顏色

<img width="554" alt="image106.png" src="docs/readme/image106.png" />
<img width="554" alt="image107.png" src="docs/readme/image107.png" />

### 第23次測試: 空的方塊跟構件長一樣

目前顏色設定

<img width="554" alt="image108.png" src="docs/readme/image108.png" />

### 第24次測試: 載入相同檔案時間縮短

載入學生檔案很久，要 3'10"，修改完後只需要 0'15"

- 第一次匯入：時間不變（約 3 分鐘），轉換時順便把快照存起來。
- 之後再匯入同一批：檔案沒變的就跳過開檔，只有被修改過的檔案會重新開檔，例如 pyRevit 重新產生的錯誤模型。

### 第25次測試: 紀錄元件ID

<img width="220" alt="image109.png" src="docs/readme/image109.png" />

### 第26次測試: 檔名自動對齊

<img width="554" alt="image110.png" src="docs/readme/image110.png" />

（學生4 -> 不修改）

<img width="554" alt="image111.png" src="docs/readme/image111.png" />

- 檔名自動對齊

<img width="239" alt="image112.png" src="docs/readme/image112.png" />

### 第27次測試: 名稱不同、材質相同判定正確；造型牆比對

- 名稱不同可以忽略，只要材質一樣就通過，例如：RC 基本牆 12CM -> 12CM

<img width="444" alt="image113.png" src="docs/readme/image113.png" />
<img width="382" alt="image114.png" src="docs/readme/image114.png" />

- 造型牆

<img width="409" alt="image115.png" src="docs/readme/image115.png" />
<img width="444" alt="image116.png" src="docs/readme/image116.png" />

手動修改造型牆外型

1. 學生79 修改造型牆斷面形狀

<img width="268" alt="image117.png" src="docs/readme/image117.png" /> <img width="271" alt="image118.png" src="docs/readme/image118.png" />
<img width="269" alt="image119.png" src="docs/readme/image119.png" /> <img width="263" alt="image120.png" src="docs/readme/image120.png" />

2. 學生80 修改造型牆路徑

<img width="273" alt="image121.png" src="docs/readme/image121.png" /> <img width="256" alt="image122.png" src="docs/readme/image122.png" />

### 第28次測試: 介面調整

1. 「匯出比對資料」按鈕刪除

<img width="245" alt="image123.png" src="docs/readme/image123.png" /> <img width="290" alt="image124.png" src="docs/readme/image124.png" />

2. 構件類別按照 Revit 的類別分類（建築、結構、機械、電氣、配管、基礎結構）

<img width="212" alt="image125.png" src="docs/readme/image125.png" />

<img width="159" alt="image126.png" src="docs/readme/image126.png" /> ➡️ <img width="160" alt="image127.png" src="docs/readme/image127.png" />

### 第29次測試: Excel 報告、自動評分、抄襲檢查、功能區按鈕

1. 功能區按鈕

- Revit 上方新增「BIM 批改」分頁，按「開啟批改面板」就能開，不用再從 Add-In Manager 開
- 面板已經開著時再按一次，只會把面板帶到最前面
- 新增 `安裝到Revit2024.bat`：自動填好 DLL 路徑、裝到 Revit 2024

2. 面板操作

- 關閉面板時自動清除標色、關閉學生模型（避免助教存檔時把標色存進標準模型）
- 新增「並排檢視（不標色）」：標準模型和學生模型左右並排但不上色
- 同一位學生切換「標色／不標色」時，不重新開檔，畫面維持在原本的位置與視角
- 「清除標色」改名為「清除」
- 錯誤詳細多一行吐槽文案

3. Excel 報告（.xlsx）

- 「匯出 Excel 報告」：全班總覽一份＋每位學生各一份
- 全班總覽的工作表：全班總覽、全部錯誤、疑似抄襲、載入時間、評分標準、說明
- 每個錯誤附一句吐槽文案，例如「【結構柱】高了約 500 mm，是踩到增高墊了嗎？」
- 自己寫 xlsx 格式，不用另外裝套件（避免 ClosedXML 在 Revit 裡 DLL 衝突）

4. 自動評分

- 百分制（1～100）或等第制（A+～F）
- 「評分標準設定」按鈕：助教可以改每種錯誤扣幾分、各類別權重、每種錯誤最多扣幾分、等第門檻
- 預設：缺少 -5、多餘 -3、屬性錯誤／旋轉錯誤／位置偏移 -2
- 設定存在 `文件\BIM批改系統\評分標準.json`
- 學生清單、Excel 報告都會顯示成績

5. 抄襲檢查（「抄襲檢查」按鈕＋Excel「疑似抄襲」頁）

- 相同構件：比對構件的 UniqueId（Revit 建立構件時就固定的身分證），抓「拿別人的檔案修改」
- 共同錯誤：比對兩人犯的錯是否一模一樣（同一個構件、同樣的錯法），抓「複製貼上到新檔」（UniqueId 會換掉，但錯誤不會變）
- 同一種錯法只算 1 種；超過兩成學生都犯的錯視為常見錯誤，不算
- 模擬測試：80 份測試模型沒有誤判；複製貼上的抄襲 100% 抓到，修掉三分之一再加自己的錯也有 78%

6. 載入時間紀錄（量化報告用）

- 每次匯入都記錄標準模型、每位學生的開檔、解析時間，以及比對、驗證時間
- 累積在 `文件\BIM批改系統\載入時間紀錄.csv`，Excel 報告也有「載入時間」頁

7. pyRevit 產生器：新增「重建全部構件」選項（測試中）

- 改完錯誤後，把所有構件複製到原位、刪掉原本的，UniqueId 全部換新，模擬學生自己從頭建模
- 重建後自動核對位置、類型、角度、外框，對不上就取消重建，並輸出「重建核對.csv」
- 錯誤的亂數種子不變：重建版和不重建版的錯誤一樣，可以拿來測試「共同錯誤」抄襲檢查

### 第30次測試: 標高不同、容差設定、全班錯誤統計、上一個錯誤、重建模型抄襲測試

1. 錯誤說明更清楚

- 構件只有高度放錯（水平位置沒動）時，改說「【結構柱】標高不同：應為 Z=…，學生放在 Z=…（高了 500 mm）」；柱子會再提醒檢查底部／頂部標高
- 內建族群轉了 90 度（外框長寬互換）時，原本顯示兩句「外框長應為 6500、學生 6015；外框寬應為 6015、學生 6500」，改成一句「方向轉了 90 度（外框長寬互換：應為 6500 × 6015 mm，學生的是 6015 × 6500 mm）」
- 刪掉一面造型牆時，旁邊和它接合的造型牆外形會跟著變。以前會多算一個「屬性錯誤」，現在併進「缺少」那一筆，註明「旁邊和它接合的 N 個構件因此外形改變，不另外算」

2. 容差設定＋進度條

- 「容差設定」按鈕（在「評分標準設定」旁邊）：助教可以調位置、尺寸、角度的容許誤差
- 預設：一般構件 50 mm、梁 100 mm、大型構件 500 mm、樓梯 300 mm、設備 100 mm、內建族群 100 mm、旋轉 1°（和之前寫死在程式裡的一樣）
- 設定存在 `文件\BIM批改系統\容差設定.json`；按儲存後自動重新比對全部學生
- 匯入、比對時顯示進度條（例如「比對中 3/80」）
- Excel「說明」頁會列出這次用的容差

3. Excel 全班錯誤統計

- 新增「全班錯誤統計」頁：每種錯誤、每個構件類別、每個樓層各有幾個錯、占多少比例
- 新增「最多人錯的構件」頁：被最多學生弄錯的前 30 個構件，方便上課講解

4. 面板操作

- 「顯示目前錯誤」改成「◀ 上一個錯誤」，和「下一個錯誤」搭配使用；還沒開始瀏覽時按「上一個」會跳到最後一個錯誤
- 多餘構件的顏色從藍色改成綠色，避免和 Revit 選取構件的藍色搞混
- 錯誤詳細最上面加一行顏色說明：紅＝缺少、綠＝多餘、黃＝位置偏移／旋轉、紫＝屬性錯誤、藍＝目前選取的構件
- 跳到錯誤時，大型構件（例如繞屋頂一圈的造型牆）會整個框進畫面；以前畫面對準構件外框的中心，可能停在屋頂中間的空地，看不到構件

5. pyRevit「重建全部構件」測試完成

- 78 份錯誤模型全部重建成功；每份約 67 個構件不重建（內建族群、空心切割，以及和它們接合的構件，重建會讓外形跑掉）
- 重建後的模型彼此之間沒有相同的 UniqueId，和標準模型只共用約 3.6%，不會再全部被判成「與標準答案相同」
- 用驗證資料重跑：77/78 判定正確。第 65 份是產生器的問題（同一個構件被兩種錯誤改到），已修正
- 產生器修正：
  - 同一個構件不會同時被兩種錯誤修改
  - 修改時如果讓旁邊接合的內建族群外形跟著改變（超過 10 mm），就取消、換別的構件

6. 借作業抄襲測試

- C0000001：學生 063 的檔案原封不動交出去
- C0000002：學生 063 的檔案，刪掉幾個構件（屋頂造型牆、FL6 一面牆、RF 一扇窗）後交出去
- 和 78 份重建模型一起做抄襲檢查（共 80 位學生）：
  - 只抓到 063、C0000001、C0000002 三人互相抄（3 組 × 相同構件／共同錯誤兩種依據 = 6 筆），全部「高度可疑」
  - 其他學生沒有誤判，也沒有人被判成「與標準答案相同」

7. 驗證

- 原本 80 份測試模型：80/80 判定正確，改版前後錯誤清單完全一樣（只有說明文字變了）
- 容差全部用預設值時，結果和改版前一樣；放寬容差時結果照預期變少（例如一般構件放寬到 400 mm，「柱位置偏移 300」就不算錯）

### 第31次測試: 比對範圍、樓層比對、分級扣分、問題摘要、歷屆作業誤判修正

1. 比對範圍設定（分階段作業）

- 面板新增「比對範圍設定」按鈕：每個標準模型（每個階段）各存一份，可以勾選不比對的構件類別、填名稱關鍵字（例如「車道」會一起排除車道的樓板、梁、地形），學生多畫到下一階段的樓層不算多餘
- 設定存在 `文件\BIM批改系統\比對範圍\<標準檔名>.json`；被排除的構件不顯示錯誤、不扣分，面板和 Excel 說明會寫排除了什麼
- 模擬：學生先畫到下一階段的 183 個多餘 → 0；還沒畫的地形、車道 14 個缺少 → 0；真正的錯誤（少一根柱）仍然抓得到
- 樓層範圍評分：「樓層範圍」下拉選單多了「B1～FL1」「B1～FL3」…（由最下層累計到某一層）；選了單一樓層或樓層範圍時，分數、完成度、匯出的 Excel 都只算這幾層，所以每個階段都可以用同一個完整的標準模型批改。例：用 HW4 滿分模型批 HW3 張秀芳選「B1～FL3」得 62 分（和用 HW3 滿分模型一樣）；選全部樓層會變 42 分（完成度 42%）

2. 樓層比對

- 快照多記錄樓層名稱和高程（要重新建置、重新匯入才有）
- 樓層高程畫錯：每層算 1 個錯誤，那一層和上下相連的構件換算回正確高度後再比對，其他錯誤照常抓得到；整棟一起偏移不算錯
- 樓層名稱打錯（例如 FL3 打成 3F）：只提醒、不扣分（面板錯誤詳細、Excel「提醒（不扣分）」欄）
- 模擬：FL3 高了 100 mm 從 123 個錯 → 1 個；層高打錯逐層累加 431 → 11 個

3. 容差常用設定

- 容差可以填 0（完全一樣才算對）；比對時內部用 0.01 mm 避開浮點誤差
- 容差設定視窗上方加「常用設定」：內建「系統建議」「嚴格（0 mm）」，可以另存自己的常用設定（`文件\BIM批改系統\容差常用設定.json`）
- 預設仍是系統建議

4. 分級扣分

- 錯誤分三級，扣分和上限依序遞減：缺少（沒做）每個 3 分、最多 20 分；做錯（多餘、屬性、旋轉、偏移）每個 1.5 分、每一種最多 5 分；些微錯誤（位置或尺寸差距 ≤ 100 mm）每個 0.5 分、最多 3 分
- 分數不超過完成度（完成度＝標準模型的構件中有畫的比例），沒畫完的作業不會因為上限拿高分
- 都可以在「評分標準設定」修改；舊的評分標準.json 若還是舊預設值會自動換成新的
- Excel 全班總覽多「完成度」「其中些微錯誤」欄；錯誤類型後面標「（些微）」

5. 問題摘要（學生不會被幾百個錯誤嚇到）

- 個人 Excel 報告第一頁「問題摘要」：同一類構件、同一種錯合成一件事，依影響大小排序，前 5 項標「先修」，些微錯誤排最後；每項寫幾處、哪幾層、怎麼改、對應錯誤清單編號，好幾層都有時提醒「可能是複製樓層時一起帶過去」
- 面板錯誤詳細最上面列出前 5 項；全班總覽多「主要問題（前 3 項）」欄
- 只整理顯示方式，比對結果和分數不變
- HW3 張秀芳：179 個錯誤 → 39 件事（前 5 項：牆高不對 36、少了衛浴 10、窗高度不對 14、多畫了衛浴 12、少了牆 4）；謝喬勛：94 個 → 31 件事

6. 歷屆作業測試（112.1 學期 HW1～HW4）與誤判修正

- 中英文版 Revit：英文樣板的預設材質（Default Wall、Default Floor）等於沒指定；Concrete＝混凝土 - 現場澆注混凝土、Glass＝玻璃（類別、密度相同就算一樣）；族群 Concrete-Rectangular-Column＝混凝土柱-矩形
- 類型名稱寫法不同不算錯：35 x 60cm＝35x60＝35*60cm、1230 mmx720 mm＝72 x 123 cm、公用＝Public、Public／Private 先算一樣、複製類型的編號
- 柱：矩形 180°、正方形 90°、圓柱任何角度外形相同不算旋轉；柱換類型只算類型錯誤
- 門窗內外、左右相反只提醒、不扣分；標準是門、學生放了窗 → 1 個類型錯誤；角窗拆成兩個畫 → 1 個「畫法不同」
- 衛浴、設備在附近換了類型或族群 → 1 個類型錯誤（不算缺少＋多餘）；衛浴、設備、坡道記錄實際大小，大小一樣就不比類型名稱（要重新匯入）
- 牆在同一直線上分段不同（例如在門口斷開、一面長牆穿過柱子）：畫的範圍一樣只提醒，不一樣算 1 個「畫法不同」；牆類型名稱不同但厚度相同（RC 牆 12cm＝Generic - 12cm）配對時算同一種
- 樓板分塊不同（標準 2 塊、學生 1 塊）→ 1 個「畫法不同」（快照多記錄樓板外框，要重新匯入）
- 配對改進：先找方向相同的構件（直向的牆不會搶走旁邊的橫向短牆變成旋轉錯誤）；缺少／多餘從最像的開始配、範圍 1.5 m；一起移動的構件（位移差 15% 內）合成 1 個局部整體偏移；同一個構件不會出現在兩個錯誤
- HW4 追加：衛浴、設備的位置改用外框中心（浴缸插入點在角落，轉 180 度放在同一位置時以前會變成缺少＋多餘）；放錯樓層（水平位置一樣、差一兩層）算 1 個位置錯誤；族群重複載入時 Revit 自動加的編號不算不同（混凝土樑-矩形1＝混凝土樑-矩形＝Concrete-Rectangular Beam）；類型名稱沒寫單位當公分（40 x 70＝_40*70cm）；很短的牆（長度不到厚度 2 倍的牆墩）不算旋轉錯誤
- 結果（括號是助教分數）：

| 作業 | 錯誤數（修正前 → 後） | 分數 |
|---|---|---|
| HW1 林羽晨 | 15 → 7 | 91（80） |
| HW2 張秀芳 | 106 → 36 | 81（80） |
| HW2 林宥維 | 75 → 39 | 72（70） |
| HW3 張秀芳 | 660 → 179 | 62（75） |
| HW3 謝喬勛 | 127 → 94 | 62（80） |
| HW4 張秀芳 | 888 → 521 | 57（78） |
| HW4 林羽晨 | 546 → 302 | 57（70） |

7. 驗證

- 原本 80 份測試模型：80/80 判定正確；重建 78 份：77/78（第 65 份是產生器的測試資料問題）。第 32 份「洗手台類型錯」換上的類型實際大小和原本一樣，依「大小相同算同一種」改成 0 個錯誤（答案表已註明）
- 「全部錯誤各一個」綜合模型（pyRevit 產生器第 78 種：在同一個模型裡把 51 種錯誤各做一次，再加樓層改名、樓層高程 +100 mm）：答案 51 個，批改 51 個，每一項都對得上。修正了測試中發現的 3 個問題：樓層高程改了，接在那一層的牆高跟著變不另外算；多出來的柱不會把附近梁的偏移併進去；原地重複的構件（例如重複的樓梯）不會被拿去配旁邊缺少的構件
- 抄襲檢查：仍然只抓到 063、C0000001、C0000002 三人（6 筆都是高度可疑）
- 比對範圍 6 種情境、樓層 12 種情境、樓板分塊 5 種情境的模擬都正確
- 穩定性：某一份學生模型比對失敗時，只有那位顯示「比對失敗：原因」，其他學生照常；配成位置偏移的構件方向也不同時，說明會補上旋轉角度
- 比對速度：名稱比對結果會記起來重複用，離線測試（只跑比對程式、不開 Revit）80 份從約 5 分鐘 → 35 秒
- Revit 2024 內實測（12/12，5 次匯入）：第一次匯入每份開檔＋讀取約 12 秒；檔案沒改過再匯入每份 0.1 秒（讀快取）；80 份讀快取再比對共約 6 分鐘，其中比對 317 秒（每份約 4 秒，是離線的 9 倍，原因待查）
- 匯入速度：快照快取以前「每重新建置一次就全部作廢」，80 份都要重新開 Revit 檔（很慢、Revit 容易吃光記憶體當掉）；改成手動的解析版本（`SnapshotCache.ParserVersion`），只有 Class1.cs 讀取方式改了才重新轉換；自動驗證直接用面板比對好的結果，不再重複比對；每開關 10 個檔釋放一次記憶體

### 第32次測試: 支援 Revit 2026

- Revit 2025 起改用 .NET 8，Revit 2024 的外掛不能直接拿去用。專案檔改成新格式，一次建置同時產生 Revit 2024（.NET Framework 4.8）和 Revit 2026（.NET 8）兩個版本，程式碼共用同一份
- 新增 `安裝到Revit2026.bat`；`安裝到Revit2024.bat` 和 Revit 2024 的 DLL 位置都沒變，原本的安裝照常可用
- 程式裡沒有用到 Revit 2025/2026 已移除的 API（元件編號本來就用 `ElementId.Value`），所以比對邏輯不用改
- .NET 8 的 Windows Forms 也有一個 `TaskDialog`，和 Revit 的 `TaskDialog` 撞名，3 個指令檔（BatchExportCommand、CompareCommand、TaPanelCommand）指定用 Revit 的
- 快照快取兩個版本分開存：Revit 2026 開 2024 的學生檔會先升級，讀到的資料可能有一點不同，所以不共用；Revit 2024 原本的快取仍然有效
- 8 個舊的 Big5 編碼程式檔改成 UTF-8（.NET 8 的編譯器預設用 UTF-8 讀檔，Big5 的中文會變亂碼）；刪除 `packages.config`，Newtonsoft.Json 改由專案檔直接引用
- 待 Revit 2026 實測：自動驗證重建 81 份（預期 78 位一致、1 位不一致、2 位沒有預期數）、面板版面、比對速度

---

## 未來規劃

| 項目 | 說明 |
|---|---|
| 大模型分數校正 | 目前每一種錯誤都會扣到上限，HW3、HW4 這類大模型分數集中在 57～62（助教 70～80）。扣分上限應依模型大小或完成度調整，需要更多份有助教分數的作業來校正 |
| 牆定位線換算 | 學生把牆的定位線設成「塗層面：外部」時，位置線和中心差半個牆厚，可能被判成些微偏移。要在 Class1.cs 換算回中心線（改完要更新 `SnapshotCache.ParserVersion`） |
| 自動化回歸測試 | 80 份、重建 78 份、歷屆 HW1～HW4 快照做成固定檢查；名稱判斷規則（中英文、單位、編號、Public／Private）加單元測試 |
| 錯誤詳細顯示效能 | 一個學生幾百個錯誤時，面板改成一次寫入、先顯示前 100 個 |
| 程式結構 | ComparisonEngine.cs 改成 UTF-8（中文不用寫成 \uXXXX），拆成配對、屬性比對、合併規則幾個檔案 |
| 欄杆、樓梯比對 | 改看實際構成（欄杆樣式、平台），不只看類型名稱 |
| 學生端自我檢查 | 學生交作業前用同一套比對先看「問題摘要」，看不到標準答案細節 |
| 背景批次解析 | 不用在 Revit 裡一個一個開檔就能轉成快照，大量學生檔匯入更快、更穩 |
| 構件類別改用 BuiltInCategory | 不依賴中文版 Revit 的類別名稱 |
| 最佳配對 | 目前是「從最像的開始配」，完整的最佳配對（匈牙利演算法）留待之後 |
| Revit 內比對效能 | Revit 內每份比對約 4 秒，是離線測試的 9 倍。先改用 Release 建置，再找出慢的原因，目標 80 份在 1 分鐘內比對完 |
| Revit 2026 實測 | 程式已可同時建置 Revit 2024／2026 版本（第32次測試），還要在 Revit 2026 跑一次自動驗證、確認面板版面和速度 |

## 檔案結構

| 檔案 | 說明 |
|---|---|
| `RevitGradingTool/Class1.cs` | 模型解析器：讀取所有比對的構件（位置、類型、材質、尺寸、內建族群外形、樓板外框、衛浴設備坡道的實際大小）和樓層高程，轉成快照 |
| `RevitGradingTool/Snapshot.cs` | 快照資料結構（含 UniqueId；不引用 Revit API，驗證工具也能用） |
| `RevitGradingTool/SnapshotCache.cs` | 快照快取：檔案沒變就不重新開檔，加速匯入 |
| `RevitGradingTool/ComparisonEngine.cs` | 比對引擎：空間配對、偏移校正、錯誤合併、屬性與外形比對（容差可調）、中英文名稱對照、牆與樓板分段不同、記錄每個錯誤差多少 mm |
| `RevitGradingTool/LevelCheck.cs` | 樓層比對：樓層高程錯每層算 1 個錯、名稱錯只提醒，構件換算回正確樓層再比對 |
| `RevitGradingTool/ComparisonScope.cs` | 比對範圍：這一階段不評分的類別、名稱關鍵字、多畫的樓層 |
| `RevitGradingTool/ComparisonScopeStore.cs` | 比對範圍存檔與讀檔（`文件\BIM批改系統\比對範圍\<標準檔名>.json`） |
| `RevitGradingTool/ComparisonScopeDialog.cs` | 比對範圍設定視窗 |
| `RevitGradingTool/IssueSummary.cs` | 問題摘要：同樣的錯合成一件事，依影響大小排序，告訴學生先修哪幾件 |
| `RevitGradingTool/AutoImportEvent.cs` | 在 Revit 主執行緒開啟標準與學生模型、解析並比對 |
| `RevitGradingTool/App.cs` | Revit 啟動時建立「BIM 批改」功能區分頁與按鈕 |
| `RevitGradingTool/TaPanel.cs` | 助教側邊欄 UI（學生清單、樓層與構件類別篩選、錯誤詳細與主要問題、提醒、成績、抄襲檢查、評分標準／容差／比對範圍設定、上一個／下一個錯誤、進度條） |
| `RevitGradingTool/TaPanelCommand.cs` | 開啟助教面板的 Revit 指令（功能區按鈕）、匯出 Excel |
| `RevitGradingTool/HighlightManager.cs` | 在 Revit 模型上標色錯誤（紅＝缺少、綠＝多餘、黃＝位置偏移／旋轉、紫＝屬性錯誤） |
| `RevitGradingTool/HighlightEvent.cs` | 標色、並排檢視（不標色）、開啟學生模型、跳到錯誤、關閉面板時清除的 ExternalEvent |
| `RevitGradingTool/ExcelExporter.cs` | 匯出 Excel 報告（全班總覽＋每位學生一份：問題摘要、錯誤清單、成績、完成度、提醒、吐槽文案、抄襲、全班錯誤統計、載入時間） |
| `RevitGradingTool/XlsxWriter.cs` | 不靠外部套件寫出 .xlsx |
| `RevitGradingTool/ErrorRoast.cs` | 錯誤的吐槽文案 |
| `RevitGradingTool/GradingScheme.cs` | 評分標準與計分（百分制／等第制；缺少＞做錯＞些微錯誤分級扣分、扣分上限、分數不超過完成度） |
| `RevitGradingTool/GradingSchemeStore.cs` | 評分標準存檔與讀檔（`文件\BIM批改系統\評分標準.json`） |
| `RevitGradingTool/ToleranceSettings.cs` | 容差設定（各類構件的位置、尺寸、角度容許誤差） |
| `RevitGradingTool/ToleranceSettingsStore.cs` | 容差設定存檔與讀檔（`文件\BIM批改系統\容差設定.json`、常用設定 `容差常用設定.json`） |
| `RevitGradingTool/ToleranceDialog.cs` | 容差設定視窗（常用設定：系統建議、嚴格 0 mm、自訂另存） |
| `RevitGradingTool/PlagiarismChecker.cs` | 抄襲檢查：相同構件（UniqueId）＋共同錯誤 |
| `RevitGradingTool/ImportTiming.cs` | 載入時間紀錄（`文件\BIM批改系統\載入時間紀錄.csv`） |
| `RevitGradingTool/Validation.cs` | 測試模型自動驗證：對照答案表，存下「驗證資料」快照 |
| `RevitGradingTool/BatchExportCommand.cs` | 批次把 .rvt 匯出成 JSON 快照 |
| `RevitGradingTool/CompareCommand.cs` | 比對兩份 JSON 快照的 Revit 指令 |
| `RevitGradingTool/RevitGradingTool.addin` | Revit 外掛設定檔（安裝用範本） |
| `RevitGradingTool/RevitGradingTool.csproj` | 專案檔：一次建置 Revit 2024（net48）和 Revit 2026（net8.0-windows）兩個版本 |
| `安裝到Revit2024.bat` | 一鍵把外掛安裝到 Revit 2024 |
| `安裝到Revit2026.bat` | 一鍵把外掛安裝到 Revit 2026 |
| `pyRevit/BIMGrading.extension/.../GenErrorModels.pushbutton/script.py` | pyRevit 錯誤模型產生器：從標準模型產生測試學生與答案表（可選「重建全部構件」） |
| `tools/GradingValidator` | 離線驗證工具：用「驗證資料」快照重跑比對，找出判定錯誤 |
