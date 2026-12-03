# Hexa

マルチモニター用のファイルマネージャー (Windows / C# + WinUI 3)。

## ビルドと起動

.NET 10 SDK 以降が必要です (Windows App SDK は NuGet から取得され、アプリに同梱されます)。

```powershell
dotnet build src/Hexa/Hexa.csproj
```

```powershell
.\src\Hexa\bin\Debug\net10.0-windows10.0.19041.0\win-x64\Hexa.exe
```

## 使い方

- **Ctrl+Alt+E**: マウスのあるモニターに Hexa を最前面で表示。もう一度押すと隠す。
- ウィンドウはモニターごとに 1 つ。タブの組 (追加・閉じる・各タブのフォルダー) は全ウィンドウで同じ。どのタブを見ているかはモニターごとに別。
- 閉じるボタンは「隠す」だけ。終了は右上の「…」→「Hexa を終了」。
- Hexa をもう一度起動すると、動いている Hexa のウィンドウが表示される (2 つ目は起動しない)。

| 操作 | キー |
| --- | --- |
| 開く (フォルダーへ移動 / ファイルを関連付けで開く) | ダブルクリック, Enter |
| 戻る / 進む | Alt+← / Alt+→, Backspace, マウスの戻る・進むボタン |
| 上へ | Alt+↑ |
| 更新 | F5 (フォルダーの変更は自動でも反映) |
| アドレスバーへ | Ctrl+L, Alt+D |
| 新しいタブ / タブを閉じる | Ctrl+T / Ctrl+W |
| 次のタブ / 前のタブ | Ctrl+Tab / Ctrl+Shift+Tab |
| サイドバーの開閉 | Ctrl+B |
| ターミナルの開閉 | Ctrl+@ (日本語キーボード。英語キーボードでは Ctrl+`) |
| プレビュー (もう一度押すか Esc で閉じる) | Space |
| パスをコピー | Ctrl+Shift+C |
| 切り取り / コピー / 貼り付け | Ctrl+X / Ctrl+C / Ctrl+V (Explorer とも相互に貼り付けられる) |
| 名前の変更 | F2 |
| 削除 (ごみ箱へ) | Delete |

- 右クリックメニュー: 開く、新しいタブで開く、プログラムから開く、プレビュー、切り取り、コピー、貼り付け、すべて展開、圧縮 (ZIP)、変換、パスのコピー、ピン留め、名前の変更、削除、共有、プロパティ。
- 「…」メニュー: コンパクト表示、サイドバー、フォルダーの合計サイズ (ストレージ解析の列) の切り替え。
- 列の見出しをクリックすると並べ替え。合計サイズの列では、フォルダーとファイルを混ぜて大きい順に並ぶ。
- 展開・圧縮・変換の結果は元のファイルと同じフォルダーに出る。同じ名前があれば上書きせず「名前 (2)」にする。進み具合は画面下に出て、×で中止できる。

### 展開 (解凍)

- ZIP は .NET 標準の機能で展開する。日本語環境で作られた ZIP (Shift_JIS のファイル名) も文字化けしない。
- 7z / RAR / tar / gz / xz / bz2 / iso / cab など、ZIP 以外は同梱の 7-Zip (7z.dll) で展開する。暗号化された書庫はパスワードを聞く。tar.gz などは中の tar まで一度に展開する。
- 展開先フォルダーの外を指すエントリ (`..` を含むパスなど) は書き出さず、件数だけ知らせる。

### 変換

- 画像: JPEG / PNG / BMP / GIF / TIFF (Windows 標準の画像機能)。
- 動画・音声: MP4 / WebM / GIF アニメ / MP3 / M4A / WAV / FLAC / Opus。**FFmpeg が必要**。`Hexa.exe` と同じフォルダーか、PATH の通った場所の `ffmpeg.exe` を使う (例: `winget install ffmpeg`)。

### ターミナル

- ウィンドウの下に組み込み。PowerShell 7 (`pwsh`) があればそれを、なければ Windows PowerShell を開く。
- 見出しのボタンで、今のフォルダーへ移動 (`cd`)・再起動・閉じる。上の境目をドラッグして高さを変えられる。

設定 (タブ、表示の切り替え、ピン留めなど) は `%LOCALAPPDATA%\Hexa\settings.json`、エラーの記録は同じフォルダーの `error.log` に保存されます。

## 同梱しているもの

| もの | 版 | ライセンス | 置き場所 |
| --- | --- | --- | --- |
| 7-Zip (7z.dll) | 26.06 | GNU LGPL + BSD 3-clause + unRAR の制限 | `src/Hexa/ThirdParty/7-Zip/` (`License.txt`) |
| xterm.js / addon-fit | 6.0.0 / 0.11.0 | MIT | `src/Hexa/ThirdParty/xterm/` (`LICENSE`) |

- unRAR の制限により、7z.dll の RAR 展開のコードを RAR 圧縮の作成に使うことはできない (Hexa は展開だけ)。
- FFmpeg は同梱していない。配布物に含める場合は、そのビルドのライセンス (LGPL / GPL) を確認すること。
