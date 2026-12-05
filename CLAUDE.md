# Hexa: マルチモニター用ファイルマネージャー(Windows)

## 目的
- 4モニターでの作業中、Explorerが他のウィンドウの後ろに隠れて、開いているか分からなくなる。
- 毎回新しいExplorerを開いてしまい、目的のフォルダを開いているウィンドウが分からなくなる。
- これを解消するファイルマネージャーを自作する。

## 決定事項
- 対象はWindowsのみ。Macは考えない。
- 言語・UIは C# + WinUI 3。
- 物理モニターごとにウィンドウを持たせる。
- すべてのウィンドウで、開いているフォルダを同期する。
- ショートカットキーで、作業中のモニターにオーバーレイ表示する。
- Explorerにこだわらず、独自のファイルマネージャーでもよい。既存OSSをベースにしてもよい。
- 圧縮・解凍機能を内蔵する。解凍は多形式(ZIP / 7z / RAR など)、圧縮はZIPのみ。
- ファイル変換機能を内蔵する。対象は画像と、動画・音声。
- 圧縮・解凍とファイル変換は、基本機能(一覧表示、フォルダ移動、モニターごとのウィンドウと同期)ができた後に作る。
- 作り方: 独自のファイラーを小さく一から作る。(2026-12-03 承認)
- 「作業中のモニター」はマウス位置で決める。(2026-12-03 承認)
- ホットキーは、押すとマウスのあるモニターのウィンドウを最前面に表示、もう一度押すと隠す。キーは仮に Ctrl+Alt+E。(2026-12-03 承認)
- 追加機能は次の段階の順に作る。(2026-12-04 承認)
  - 済み: マウスカーソルのモニターへのオーバーレイ、サイドバー(クイックアクセス、ピン留め、ドライブ)。
  - 段階1(今の画面への追加): パスをコピー、右クリックメニュー、コンパクトモード、アイコンの色付けの拡張(今はドライブ、フォルダー、ファイルの3色のみ)、サイドバーの開閉、Ctrl+Tで新規タブ。
  - 段階2(中身を見る): スペースキーでのプレビュー。
  - 段階3(ツール): ZIPなどの解凍、変換ツール、ストレージ解析ツール、ターミナル。
- 追加機能の仕様。(2026-12-04 承認)
  - パスをコピー: 右クリックメニューに入れる。コピーするパスは `""` で囲まない。ショートカットは Ctrl+Shift+C。
  - 右クリックメニュー: Hexa独自の項目だけにする(Explorerのシェルメニューは出さない。他アプリが足す「アプリ拡張機能」は使えない)。(2026-12-04 承認)
    - 段階1: 開く、プログラムから開く(Windows標準の「別のプログラムを選択」画面を呼ぶ)、パスのコピー、ピン留め(Explorerの「お気に入りに追加」に当たる)、プロパティ(Windows標準の画面を呼ぶ)。
    - 後の段階(ファイルを変える操作): 切り取り、コピー(ファイルとしてクリップボードに載せ、Explorerにも貼り付けられる)、貼り付け、名前の変更、削除(ごみ箱へ)、共有(Windowsの共有画面)。
    - 段階3: すべて展開、圧縮先(ZIPのみ)。
  - アイコンの色付け: 拡張子ごとに色を付ける。左側のサイドバーの項目(ドキュメント、デスクトップなど)も色で見分けられるようにする。
  - サイドバー: 閉じたり開いたりできる。
  - タブ: Ctrl+Tで新規タブを開く。全モニターのウィンドウで同じタブの組を持つ(タブの追加・閉じる・各タブのフォルダーを同期する)。どのタブを選んで見ているかはモニターごとに別。
  - プレビュー: スペースキーで、MacのFinderのクイックルックのようにポップアップでさっと見る。「内蔵プレビュー」はこのポップアップをHexa自身で持つことを指す。
  - ターミナル: ウィンドウの中に組み込む。閉じたり開いたりできる。
  - ストレージ解析: 一覧に「フォルダーの合計サイズ」の列を足す形にする。
- 解凍は、ZIPはC#標準の `System.IO.Compression`、7z / RAR などは7-Zipの `7z.dll` を同梱してHexaのプロセスの中から呼ぶ (NanaZipと同じ考え方)。(2026-12-04 承認)
- 新しいフォルダーの作成: 何もない所の右クリックメニューと Ctrl+Shift+N。名前を聞いてから `IFileOperation` で作る。(2026-12-04 承認・実装済み)
- 動画・音声のプレビュー中は ← → で10秒戻る・進む。(2026-12-04 承認・実装済み)
- 一覧の表示形式: 特大・大・中・小アイコンと詳細。全ウィンドウ共通。中以上は画像などの縮小表示を出す。(2026-12-04 承認・実装済み)
- 段階1〜3と、後の段階のファイル操作 (切り取り・コピー・貼り付け・名前の変更・削除・共有) は実装済み。(2026-12-04)
- ホットキーは画面の「ホットキーを登録…」で変えられる(キーは1つ、既定は Ctrl+Alt+E)。(2026-12-04 承認・実装済み)
- ホットキーは「表示 / 隠す」に加えて、左・右・上・下に寄せて表示するキーも割り当てられる (既定は未割り当て)。修飾キーなしのキーや、マウスのサイドボタン・中ボタンも登録できる。(2026-12-05 指定・実装済み、`Services/HotkeyService.cs` / `Services/MouseHotkeyHook.cs`)
- ウィンドウは画面の端に寄せたコンパクトな表示にする。寄せる端(右・左・上・下)はモニターごとで、既定は右。(2026-12-04 承認・実装済み)
- 一覧の何もない所の右クリックは、開いているフォルダーの右クリックとみなし、安全な操作(新しいタブで開く、コピー、圧縮先など)を出す。切り取り・名前の変更・削除は入れない。(2026-12-04 承認・実装済み)
- Explorerと比べて足りない機能は、OneDrive関連を除いて実装する。タスク一覧は `TASKS.md`。(2026-12-04 指定・未実装)
- ZIP・7z・RARをダブルクリック (Enter・「開く」も同じ) すると、Finderのように同じ場所へ展開する。中身が1つだけならフォルダーで包まない。元の書庫は残す。(2026-12-04 指定・実装済み)
- テーマは配色プリセットで選ぶ (「その他」→「テーマ」、全ウィンドウ共通)。「標準」は今までどおり Windows の明暗と Mica。ほかはミッドナイト・グラファイト・フォレスト (暗い)、サクラ・セピア (明るい) で、背景は単色になる。(2026-12-04 承認・実装済み)
- クイックプレビューのテキストはその場で編集できる。閉じる・切り替えるときに自動保存 (Ctrl+Sでも保存)。(2026-12-04 承認・実装済み、`MainWindow.PreviewEdit.cs`)
- 2026-12-05 の指定 (実装済み):
  - Explorer のコマンド バーと同じ段 (新規作成 ⌄ / 切り取り・コピー・貼り付け・名前の変更・共有・削除 / 並べ替え ⌄ / 表示 ⌄ / …)。「…」は元に戻す・すべて選択・選択解除・選択の切り替え・プロパティ・設定。狭いと右から「…」へ入る。`MainWindow.CommandBar.cs`
  - サイドバーに Explorer の「PC」の項目 (クリックでドライブ一覧、矢印で下のドライブを開閉)。
  - 設定画面 (別ウィンドウ、「その他」→「設定…」か Ctrl+,)。全般・ウィンドウの形と大きさ・表示・操作・テーマ・ホットキー・詳細。変えた値はその場で保存・反映。`SettingsWindow.cs`
  - ウィンドウの形と大きさ: 幅・高さ・端に沿った長さ (%)・その位置・端との間隔・角の形・不透明度・常に手前・大きさ変更の可否・手で変えた大きさを覚えるか。寄せる端はモニターごと。
  - テーマを自由に編集: 自分で作った配色 (`CustomThemes`) を作る・複製・名前変更・削除し、各色 (とフォルダーのアイコンの色) を変えられる。
  - 寄せる端のショートカット: ウィンドウの中で Ctrl+Alt+矢印。グローバルのホットキー (左右上下) は既定が未割り当てのまま (12-05 の指定どおり)。設定画面の「ホットキー」から割り当てる。

- 2026-12-05 の追加指定 (実装済み):
  - 表示形式はフォルダーごとに覚える (`SettingsStore.ViewModeFor` / `FolderViewModes`)。表示形式に「カラム」を追加 (`MainWindow.ColumnView.cs`)。
  - サイドバーはドライブを上に、容量を常に表示。閉じたときはアイコンだけ残す。一覧の更新は差分だけにしてちらつきを減らす。
  - オーバーレイに加えて、ふつうのウィンドウを複数開ける (「その他」か Ctrl+N、タブは共通)。起動時に出すウィンドウは設定で選ぶ (既定はオーバーレイ)。不透明度はオーバーレイと別。
  - オーバーレイはマウスで大きさ・位置を変えられ、その形を覚える (WM_EXITSIZEMOVE を `MainWindow.Dock.cs` で受ける)。ウィンドウメッセージで模した操作 (幅・長さ・端に沿った位置・別の端への移動) で確認済み、実際のマウスでは未確認。設定画面の「ウィンドウの形と大きさ」は、外で形が変わると今の値で作り直す。
  - 詳細表示の列は「列の編集…」で表示・順番・幅を選ぶ。列にアクセス日時・拡張子・画像の大きさ・撮影日時・長さを追加。
  - 分割 (区画): タブに属し全ウィンドウで同期、最大4つ。Alt+クリック/ダブルクリックで追加。既定は横並び、区画の帯をドラッグで2×2や1:3に。帯に「タブに戻す・最小化・閉じる」。入らないときは最後に操作したのが古い区画から最小化 (最小の幅・高さは設定)。最小化はウィンドウごと。
- 2026-12-05 の追加指定 その2 (実装済み):
  - ターミナルとファイル一覧の境目を分かりやすく (境目にアクセント色の線、ターミナルの見出しに帯、ターミナルの背景はウィンドウの地の色)。
  - 設定画面「ウィンドウの形と大きさ」の見本の四角を、マウスで直接ドラッグして形を変える (内側の縁で幅・高さ、両端で長さ、真ん中で位置)。`SettingsWindow.ShapeDrag.cs`
  - 一覧の下に余白を空け、項目が多くても何もない所 (範囲選択・右クリック) を触れるようにする。範囲選択は `MainWindow.Selection.cs` (実際のマウス入力で確認済み)。
  - ショートカット (.lnk / .url)・アプリ (.exe など)・.ico は、詳細表示・小アイコンでも Windows のアイコンを出す (`FileEntry.UsesShellIcon`、`Native/ShellIcon.cs`)。.url は中の IconFile を読む。
- 一覧では、選んでいない項目か何もない所から引っ張ると範囲選択、クリックして選んである項目を引っ張るとファイルの移動・コピー。(2026-12-06 指定・実装済み、`MainWindow.Selection.cs`)
- オーバーレイはふつうのウィンドウと役目を分ける: 起動で出すのは既定でふつうのウィンドウ (`LaunchWindow`)、オーバーレイはホットキーで出し、設定の大きさのまま常に手前 (`OverlayOnTop`、既定オン)、最大化・最小化はしない。(2026-12-05 指定・実装済み)
- 2026-12-06 の指定 (実装済み):
  - サイドバーのアイコンを変えられる: クイック アクセス・ピン留め・PC・ドライブの項目の右クリック「アイコンを変更…」で記号と色を選ぶ (項目のパスごとに `SidebarIcons` へ保存、全ウィンドウに反映)。設定の「表示」に「すべて既定に戻す」。`MainWindow.SidebarIcons.cs`
  - ファイルのアイコンにバリエーション: 拡張子ごとに記号と色を変える (RAW・PSD・SVG・字幕・言語ごとのコード・JSON/YAML・スクリプト・DB・電子書籍・メール・3D・証明書と鍵など)。中アイコン以上では拡張子の札 (「PNG」など) を重ねる (設定でオフにできる)。`FileKinds.IconFor` / `BadgeText`。プレビューなどの判断に使う `FileKind` は変えていない。
  - アップデート機能: GitHub (mayumigarage/Hexa) の Releases の最新版 (タグ `v1.2.3`、`Hexa-…-win-x64.zip`) と `Hexa.csproj` の `<Version>` を比べる。設定の「詳細」→「アップデート」で確認、起動時は 1 日 1 回まで裏で確認してウィンドウの上に案内。非公開の間は GitHub のトークンを設定画面で入れる (Windows の資格情報に保存)。置き換えは Hexa の終了後に PowerShell のスクリプトが robocopy で上書きし、起動し直す。`Services/UpdateService.cs`、`Controls/UpdateDialog.cs`、`MainWindow.Update.cs`。リリースは `tools/publish-release.ps1` (`-Upload` で gh release create)。

## ビルド
- `dotnet build src/Hexa/Hexa.csproj` (net10.0 / Windows App SDK 2.7, 非パッケージ・自己完結)。
- 全ウィンドウで共有するタブの組は `Services/TabSet.cs`、タブ 1 つ分のフォルダーと履歴は `Services/NavigationState.cs`、モニターごとのウィンドウは `Services/WindowManager.cs`、端への寄せとホットキー登録の画面は `MainWindow.Dock.cs`、ホットキーは `Services/HotkeyService.cs`。
- 画面は `MainWindow.xaml(.cs)` と、右クリックメニュー `MainWindow.Menu.cs`、ドラッグ&ドロップ `MainWindow.DragDrop.cs`、プレビュー `MainWindow.Preview.cs`、ターミナル `MainWindow.Terminal.cs` / `Controls/TerminalView.xaml(.cs)` / `Terminal/index.html`。
- 絞り込みの条件は `Services/NameFilter.cs`、ショートカット (.lnk) のリンク先は `Native/ShellLink.cs`、ドラッグで渡すパスだけの IStorageItem は `Services/PathStorageItem.cs`。
- 配色プリセットは `Services/ThemeService.cs` (WinUI の標準ブラシの色を書き換える)、ウィンドウ側 (背景・明暗・メニュー) は `MainWindow.Theme.cs`。
- 設定は `Services/SettingsStore.cs` の `AppSettings`。見た目の変更は `ChangeView` (ViewChanged)、ウィンドウの形の変更は `ChangeWindow` (WindowChanged、`MainWindow.Dock.cs` が置き直す)。設定画面は `SettingsWindow.cs` (コードで組み立てる)。
- 範囲選択は `MainWindow.Selection.cs`、詳細表示の列は `MainWindow.Columns.cs` / `Services/ColumnLayout.cs` / `Controls/DetailsRow.cs`、パンくずは `Models/AddressSegment.cs`、グループ化は `Models/FileGroup.cs`。
- 元に戻す (Ctrl+Z) は `Services/UndoService.cs`、ごみ箱は `Services/RecycleBin.cs` (一覧・復元・完全に削除・空にする)、新規作成の種類は `Services/ShellNewService.cs`、送るは `Services/SendToService.cs`、ドライブの操作は `Services/DriveService.cs`、Shell.Application などを動かす STA スレッドは `Services/StaWorker.cs`。
- PC (`""`) とごみ箱 (`shell:RecycleBinFolder`) は特別な場所。`NavigationState.IsVirtual` のときは、ファイルを作る・貼り付けるなどをしない。
- ごみ箱の項目を完全に削除するときは、ごみ箱の「削除」(IContextMenu) を呼ぶ。`IFileOperation` で中の `$R…` を消すと、記録の `$I…` が残る。
- ファイル操作 (`IFileOperation`・クリップボード) は `Services/FileOperations.cs`、展開・圧縮は `Services/ArchiveService.cs` と `Native/SevenZip.cs`、変換は `Services/ConvertService.cs`、合計サイズは `Services/FolderSizeService.cs`、進み具合の表示は `Services/JobService.cs`。
- 同梱物は `src/Hexa/ThirdParty/` (7-Zip 26.06 の 7z.dll、xterm.js 6.0.0)。
- 2026-12-05 の追加機能 (TASKS.md の「追加の機能」): 検索 (サブフォルダーまで) は `MainWindow.Search.cs` と `NavigationState` の `search-ms:` のパス、タブの右クリック・固定・閉じたタブを開き直す・中クリックは `MainWindow.Tabs.cs`、クイック移動 (Ctrl+P) は `MainWindow.QuickJump.cs`、名前の一括変更は `MainWindow.BulkRename.cs` / `FileOperations.RenameManyAsync`、タスクトレイは `Services/TrayIcon.cs`、Explorer の「Hexa で開く」は `Services/ExplorerIntegration.cs`、アプリのアイコンは `Assets/Hexa.ico`。外から渡されたパスは `Program.cs` → `HotkeyService` の WM_COPYDATA → 起動中の Hexa の新しいタブ。
- パスのない場所 (ライブラリ・ギャラリー・ネットワーク・スマホ・ZIP の中) は `Services/ShellFolders.cs`。パスは `hexa-shell:` + パース名で、`NavigationState.IsShell` (IsVirtual に含む)。その中の項目は `FileEntry.IsShellItem`。`IFileOperation` などに渡すときは `ShellFolders.ToParsing` で印を外す。
- 区画: タブの区画の木は `Services/TabState.cs`
、区画の画面は `Controls/FilePaneControl.xaml(.cs)`、並べ方・最小化・帯は `MainWindow.Panes.cs`、カラム表示は `MainWindow.ColumnView.cs`、追加の列の値は `Services/FilePropertyService.cs`。ウィンドウの種類 (オーバーレイ / ふつう) は `WindowManager.cs` と `MainWindow.Dock.cs`。

## 提案済みで、明確な承認はまだの案
決定事項として扱わず、必要になったらユーザーに確認する。

- 同期は、最初は開いているフォルダだけ。
- 最初の試作のファイル操作は、一覧表示、フォルダ移動、ダブルクリックで開くまで。
- コピー、移動、削除、ドラッグ&ドロップは後の段階。(右クリックメニューは段階1に移った)
- よく使うフォルダをすぐ呼び出す道具と割り切り、凝った操作はボタンでExplorerに渡す。
- AutoHotkey案(ウィンドウを1つにしてホットキーで呼び出す)は、本命ができるまで困る場合のつなぎ。
- 画像変換はWindows標準の画像機能を使う。WebPでの出力が必要なら Magick.NET などを追加する。
- 動画・音声の変換は FFmpeg を別プロセスとして呼び出す。FFmpegは同梱せず、Hexa.exeの隣かPATHにある `ffmpeg.exe` を使う。(この形で実装済み)
- ターミナルは ConPTY + WebView2 の xterm.js で作る。(この形で実装済み)
- 圧縮・解凍と変換の出力先は元ファイルと同じフォルダとし、同じ名前があれば上書きせず別名にする。(この形で実装済み)

## 制約・注意点
- 他アプリの「開く」「保存」ダイアログ、「ファイルの場所を開く」、デスクトップ、タスクバーはExplorerのまま。
- 削除や上書きを実装する場合は、Windows標準の `IFileOperation` に任せる。
- 管理者権限のアプリやフォルダが絡むと、制限や別途の対応が出る。
- 解凍では、展開先フォルダの外に書き出すエントリ(`..` を含むパスなど)を拒否する。
- 日本語環境で作られたZIPは、ファイル名がShift_JIS(CP932)の場合があり、文字化け対策が必要。
- FFmpegはビルドによってライセンス(LGPL / GPL)が異なる。アプリを配布する場合は確認する。
- 7z.dll は LGPL + unRAR の制限付き。配布物には `ThirdParty/7-Zip/License.txt` を一緒に入れる。
- 配色プリセット: メニューなどの部品は標準ブラシを StaticResource で別名にして使うので、上書きの辞書では届かず、ブラシそのものの色を変えている。本文の `TextFillColorPrimaryBrush` は起動後に変えられない (E_ACCESSDENIED)。まだ使っていない明暗の辞書を先に書き換えると、その明暗で本文が白のままになるので、ウィンドウの RequestedTheme を決めてから書き換える。コードで色を引くときは `Application.Current.Resources[...]` ではなく、`ThemeResource` のスタイル (`SecondaryTextStyle` など) を使う (アプリ全体の明暗の色になってしまう)。
- 7z.dll とのやり取りでは PROPVARIANT は 64 ビットで 24 バイト。小さく宣言するとスタックが壊れる。
- App.xaml に `BasedOn="{StaticResource DefaultDropDownButtonStyle}"` のスタイルを置くと、起動時にネイティブで落ちる (0xC000027B)。DropDownButton の見た目は、親の Resources で `ButtonBackground` などの色を上書きして変える。
- `dotnet build` (Platform 指定なし) の出力は `bin/Debug/...`、`winapp run` は `bin/x64/Debug/...`。exe を直接起動して確かめるときは、出力先を取り違えない。
- このPCでは Claude のシェルがパッケージの中で動くため、シェルから見える `%LOCALAPPDATA%\Hexa` は仮想化された古い写しのことがある。Hexa の設定ファイルの中身は、設定画面で確かめる。

## 画面の確認 (WinUI DevTools)
- 画面に関わる変更は、ビルドに加えて WinUI DevTools で実際の画面を確認する。winapp CLI 0.8.0 (`winget install Microsoft.WinAppCli`、DevTools は実験的プレビュー) を使う。プロジェクト側の変更は不要。
- PowerShell で `$env:WINAPP_CLI_TELEMETRY_OPTOUT='1'` を設定してから実行する。`winapp` が見つからなければ `$env:LOCALAPPDATA\Microsoft\WindowsApps` を PATH に足す。
- 起動: `winapp run src/Hexa/Hexa.csproj --detach --devtools headless` (PID が表示される)。起動中だとビルドや再起動に失敗するので、先に Hexa を終了する。ビルドや確認のためなら、ユーザーが使用中のものを含め、Claude は確認せずに Hexa を終了してよい (強制終了も可)。(2026-12-04 許可) 展開・圧縮・コピーなどの実行中や、編集中のテキストがありそうなときは、先に確認する。
- 構造とプロパティ: `winapp devtools inspect --depth 3 -a <PID>`、`search`、`get-property`、`get-layout`、`diagnose-binding`。`set-property` の変更はソースに残らない。
- 見た目と操作: `winapp ui screenshot -a <PID> -o <png>`、`winapp ui invoke` / `set-value` / `send-keys`。ユーザーのファイルを変える操作はしない。
- 確認が終わったら、自分で起動した Hexa は終了する。

## テストはサブエージェントに任せる
- トークンの節約のため。(2026-12-06 指定)
- ビルドだけの確認は本体で行い、出力はエラーと警告に絞る。
- 画面の確認 (WinUI DevTools) はサブエージェントに任せる。モデルは sonnet。手順と合否が明確な単純な確認は haiku でよい。
- 依頼には、変更点、確認する操作、期待する結果を書き、「画面の確認」の節に従うことと、ユーザーのファイルを変えないことを伝える。
- 報告は、項目ごとの合否と根拠 (取得した値、失敗時はスクリーンショットのパス) だけを短く返させる。確認できなかった項目は「未確認」とする。
- 失敗の原因調査と修正は本体で行う。同じサブエージェントでの再確認は SendMessage で続ける。
- 小さな変更 (文言やコメントだけなど) では画面の確認を省き、省いたことを報告する。
