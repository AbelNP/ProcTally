# ProcTally 負載小秤

量測一段時間內，**每個程式平均用了多少 CPU 和記憶體**。輕量、免安裝，適合 mini PC。

Measure how much CPU and memory **each program really uses over time**. Lightweight and portable, made with mini PCs in mind.

[中文](#中文) ｜ [English](#english)

![ProcTally main window](docs/main.png)

# 中文

## 下載與使用

1. 下載 [`release/ProcTally.exe`](release/ProcTally.exe)（約 50 KB），放在可寫入的資料夾。
2. 雙擊執行就會自動開始量測，預設 10 分鐘。
3. 完成後看結論，或按「程式清單」看各程式排行並匯出 CSV。

需求：64 位元 Windows 10／11，使用內建的 .NET Framework 4.x，不需要系統管理員權限。EXE 沒有數位簽章，Windows 可能顯示 SmartScreen 警告。

不想一開啟就量測時，在「設定」取消「開啟程式時自動開始量測」。

## 畫面

主視窗只顯示摘要和趨勢圖。各程式結果在獨立的「程式清單」視窗：

- 按「停止」時自動開啟。量測完成時只跳通知並顯示一句結論；點通知或按「程式清單」才開啟清單。
- 量測中想看時，按「程式清單」顯示當下的快照。快照不會自動更新，按「更新」才會重新整理，以降低本程式的負載。
- 排序、筆數、分組、CPU 基準、篩選和匯出都在清單視窗；警示門檻和自動存檔在「設定」。

## 低負載與系統匣

- **低負載**（預設開啟）：每 10 秒取樣，畫面也只在取樣時更新。執行不到 10 秒的程式較容易漏算；要抓短暫尖峰時，取消勾選並改用 1 到 2 秒。
- **縮到最小**會收進系統匣，量測繼續進行，畫面停止更新。點圖示可開啟視窗，按右鍵可停止或結束。
- **量測中關閉**會先詢問；選「是」會把已量到的結果存到 `Reports\`，檔名結尾為 `_partial`。

## 長時間監看

- 已結束的程式超過 500 筆時，CPU 用量最少的會合併成一列「其他已結束程式」，CPU 總和不變。趨勢圖最多保留 20000 點，超過時解析度減半，不影響平均值。
- 按「開始」後立即顯示記憶體，1 秒後顯示第一筆 CPU（CPU % 需要前後兩次讀數），之後依取樣間隔進行。

## 數值定義

- **平均 CPU %**：量測期間該程式用掉的 CPU 時間 ÷ 整機 CPU 總時間。整機滿載為 100%；選「單核心 = 100%」時會乘上邏輯處理器數。
- **最高 CPU %**：單一取樣間隔內的最高值，取樣間隔越短越敏感。
- **私人記憶體**：私人工作集，不含共用記憶體，比較程式占用時看這一欄。
- **工作集**：含共用記憶體，同名程式加總會重複計算，等同 `Get-Process` 的 `WorkingSet64`。
- **私人增減**：目前值減去第一次看到該程式時的值；程式已結束時以 0 計算。
- **Commit**：已認可記憶體 ÷ 上限（實體記憶體 + 分頁檔）。
- **未涵蓋的 CPU**：整體 CPU 減去各程式加總，來自硬體中斷，以及兩次取樣間已結束的程式。

工作管理員的 CPU 會依處理器時脈調整，因此可能和這裡的數值略有差異。

## 警示

整體 CPU、記憶體或 Commit 超過門檻時，該列顯示 ⚠ 並變紅（Commit 使用記憶體門檻）。程式的「最高 CPU %」（整機基準）超過 CPU 門檻時，該列變紅。

## 檔案

- `settings.ini`：開始量測或關閉視窗時自動儲存；刪除即恢復預設值。
- `Reports\`：勾選「量完自動存檔」後的 CSV，以及中途關閉時保存的結果。手動停止不會自動存檔，請在清單視窗按「匯出」。
- `release\ProcTally.exe`：可直接執行的版本。
- `build.bat`：用 Windows 內建的 C# 編譯器重新產生 EXE。
- `tests\SelfTest.cs`：自動測試。

# English

The user interface is in Traditional Chinese.

## Download and use

1. Download [`release/ProcTally.exe`](release/ProcTally.exe) (about 50 KB) into a folder you can write to.
2. Double-click it. Measuring starts at once and runs for 10 minutes by default.
3. Read the one-line verdict, or press 程式清單 (program list) for the ranking and CSV export.

Requires 64-bit Windows 10 or 11 with the built-in .NET Framework 4.x. No administrator rights needed. The EXE is not code-signed, so SmartScreen may show a warning.

## Features

- Average and peak CPU and memory for every program, grouped by name or by PID, including protected system processes.
- System totals for CPU, memory and commit charge, with a trend chart and alert thresholds.
- Runs of 1 to 60 minutes, a custom length, or continuous monitoring. Samples every 1, 2, 5 or 10 seconds.
- Low-load mode (on by default) samples every 10 seconds. On an Intel N100, ProcTally itself used about 0.15% CPU with the window open and 0.03% in the tray, in a 70-second test.
- Minimises to the tray and notifies you when the run ends.
- Closing part-way offers to save what has been measured so far.
- Sort, filter, and export to CSV or text.

## Reading the numbers

- **Average CPU %** is the CPU time a program used divided by the machine's total CPU time, so 100% means every core is busy.
- **Private memory** (private working set) excludes shared memory. Use it to compare programs.
- **Working set** includes shared memory, so adding it up counts shared pages more than once.
- **Commit** is memory Windows has promised to programs, out of RAM plus page file.
- Programs that start and end between two samples can be missed. Use a shorter interval to catch brief spikes.

## Build

Run `build.bat`. It uses the C# compiler included with Windows, so no SDK is needed. The self-test is in `tests/SelfTest.cs`.

## License ｜ 授權

[MIT](LICENSE)
