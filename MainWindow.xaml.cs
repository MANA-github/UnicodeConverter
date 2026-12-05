using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using UnicordConverter.Core;
using UnicordConverter.Models;

namespace UnicordConverter;

public partial class MainWindow : Window
{
    /// <summary>「自動判定」を表す番兵。CodePage は使わない。</summary>
    private static readonly EncodingOption AutoDetect = new("自動判定", -1, false);

    private const int DetectReadSize = 256 * 1024;
    private const int PreviewMaxChars = 100_000;

    private readonly ObservableCollection<FileItem> _files = [];
    private readonly bool _initialized;
    private bool _isConverting;

    public MainWindow()
    {
        InitializeComponent();

        var lineEndings = new[]
        {
            new KeyValuePair<LineEnding, string>(LineEnding.Keep, "変更しない"),
            new(LineEnding.CrLf, "CRLF (Windows)"),
            new(LineEnding.Lf, "LF (Unix/macOS)"),
            new(LineEnding.Cr, "CR (旧Mac)"),
        };

        // ファイル変換
        FileGrid.ItemsSource = _files;
        _files.CollectionChanged += (_, _) => DropHint.Visibility = _files.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SourceEncodingCombo.ItemsSource = new[] { AutoDetect }.Concat(EncodingCatalog.All).ToList();
        SourceEncodingCombo.SelectedIndex = 0;
        TargetEncodingCombo.ItemsSource = EncodingCatalog.All;
        TargetEncodingCombo.SelectedItem = EncodingCatalog.Utf8;
        SetupLineEndingCombo(FileLineEndingCombo, lineEndings);

        // テキスト → バイト列
        EncodeEncodingCombo.ItemsSource = EncodingCatalog.All;
        EncodeEncodingCombo.SelectedItem = EncodingCatalog.Utf8;
        SetupLineEndingCombo(EncodeLineEndingCombo, lineEndings);
        EncodeFormatCombo.ItemsSource = ByteFormatter.OutputFormats;
        EncodeFormatCombo.SelectedIndex = 0;

        // バイト列 → テキスト
        DecodeFormatCombo.ItemsSource = ByteFormatter.InputFormats;
        DecodeFormatCombo.SelectedIndex = 0;
        DecodeEncodingCombo.ItemsSource = new[] { AutoDetect }.Concat(EncodingCatalog.All).ToList();
        DecodeEncodingCombo.SelectedIndex = 0;

        _initialized = true;
        UpdateEncodeOutput();
        UpdateDecodeOutput();
        UpdateMojibake();
        UpdateFileStatus();
    }

    private static void SetupLineEndingCombo(ComboBox combo, IEnumerable<KeyValuePair<LineEnding, string>> items)
    {
        combo.ItemsSource = items;
        combo.DisplayMemberPath = "Value";
        combo.SelectedValuePath = "Key";
        combo.SelectedIndex = 0;
    }

    private static LineEnding SelectedLineEnding(ComboBox combo) =>
        combo.SelectedValue is LineEnding le ? le : LineEnding.Keep;

    // =====================================================================
    // ファイル変換
    // =====================================================================

    private void AddFiles_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "変換するファイルを選択",
            Multiselect = true,
            Filter = "すべてのファイル (*.*)|*.*|テキストファイル (*.txt;*.csv;*.log)|*.txt;*.csv;*.log",
        };
        if (dialog.ShowDialog(this) == true)
            AddFiles(dialog.FileNames.Select(f => (f, (string?)null)));
    }

    private void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "変換するフォルダを選択" };
        if (dialog.ShowDialog(this) == true)
            AddFolder(dialog.FolderName);
    }

    private void AddFolder(string folder)
    {
        var patterns = ExtensionFilterBox.Text
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .DefaultIfEmpty("*.*");
        var option = RecursiveCheck.IsChecked == true ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;

        try
        {
            var files = patterns
                .SelectMany(p => Directory.EnumerateFiles(folder, p, option))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(f => !f.EndsWith(".bak", StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .Select(f => (f, (string?)folder));
            AddFiles(files);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"フォルダを読み込めませんでした。\n{ex.Message}", "エラー",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void AddFiles(IEnumerable<(string Path, string? Root)> paths)
    {
        var existing = new HashSet<string>(_files.Select(f => f.FullPath), StringComparer.OrdinalIgnoreCase);
        var added = new List<FileItem>();
        foreach (var (path, root) in paths)
        {
            if (!existing.Add(path)) continue;
            var item = new FileItem(path, root) { DetectedText = "判定中...", Status = "未変換" };
            _files.Add(item);
            added.Add(item);
        }

        UpdateFileStatus();
        if (added.Count == 0) return;
        if (FileGrid.SelectedItem is null) FileGrid.SelectedItem = added[0];

        await Task.Run(() =>
        {
            foreach (var item in added) DetectFile(item);
        });
        UpdatePreview();
    }

    /// <summary>ファイルの先頭を読み、文字コードと改行コードを判定して item に反映する。</summary>
    private static void DetectFile(FileItem item)
    {
        try
        {
            byte[] head = ReadHead(item.FullPath, DetectReadSize, out bool truncated);
            var result = EncodingDetector.Detect(head);
            item.IsBinary = result.IsBinary;
            item.Detected = result.Encoding;

            if (result.Encoding is null)
            {
                item.DetectedText = result.Note;
                item.LineEndingText = "-";
                item.Status = "対象外 (バイナリ?)";
                item.IsChecked = false;
                return;
            }

            item.DetectedText = result.Encoding.DisplayName;
            var text = TextConverter.Decode(head, result.Encoding).Text;
            item.LineEndingText = TextConverter.DescribeLineEndings(text) + (truncated ? "*" : "");
        }
        catch (Exception ex)
        {
            item.DetectedText = "読み込み失敗";
            item.Status = ex.Message;
            item.IsChecked = false;
        }
    }

    private static byte[] ReadHead(string path, int maxBytes, out bool truncated)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        truncated = stream.Length > maxBytes;
        var buffer = new byte[Math.Min(stream.Length, maxBytes)];
        stream.ReadExactly(buffer);
        return buffer;
    }

    private void RemoveSelected_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in FileGrid.SelectedItems.Cast<FileItem>().ToList())
            _files.Remove(item);
        UpdateFileStatus();
    }

    private void ClearFiles_Click(object sender, RoutedEventArgs e)
    {
        _files.Clear();
        PreviewBox.Clear();
        PreviewEncodingRun.Text = "";
        UpdateFileStatus();
    }

    private void FileGrid_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdatePreview();

    private void SourceEncodingCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initialized) UpdatePreview();
    }

    /// <summary>選択中ファイルを「読み込み」設定の文字コードで表示する。</summary>
    private void UpdatePreview()
    {
        if (FileGrid.SelectedItem is not FileItem item)
        {
            PreviewBox.Clear();
            PreviewEncodingRun.Text = "";
            return;
        }

        var encoding = ResolveSourceEncoding(item);
        if (encoding is null)
        {
            PreviewBox.Text = item.IsBinary ? "(バイナリファイルの可能性があるため表示しません)" : "";
            PreviewEncodingRun.Text = "";
            return;
        }

        try
        {
            byte[] head = ReadHead(item.FullPath, DetectReadSize, out bool truncated);
            var decoded = TextConverter.Decode(head, encoding);
            string text = decoded.Text.Length > PreviewMaxChars ? decoded.Text[..PreviewMaxChars] : decoded.Text;
            PreviewBox.Text = text + (truncated ? "\n\n… (先頭のみ表示)" : "");
            PreviewEncodingRun.Text = $"— {encoding.DisplayName}" + (decoded.HadInvalidBytes ? "  ⚠ 不正なバイトあり" : "");
        }
        catch (Exception ex)
        {
            PreviewBox.Text = ex.Message;
            PreviewEncodingRun.Text = "";
        }
    }

    private EncodingOption? ResolveSourceEncoding(FileItem item) =>
        SourceEncodingCombo.SelectedItem is EncodingOption selected && !ReferenceEquals(selected, AutoDetect)
            ? selected
            : item.Detected;

    private void BrowseOutputFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "出力先フォルダを選択" };
        if (dialog.ShowDialog(this) == true)
            OutputFolderBox.Text = dialog.FolderName;
    }

    private sealed record ConversionJob(FileItem Item, string OutputPath, byte[]? Bytes, string? Skip, EncodeResult? Encoded);

    private async void ConvertFiles_Click(object sender, RoutedEventArgs e)
    {
        if (_isConverting) return;

        var targets = _files.Where(f => f.IsChecked).ToList();
        if (targets.Count == 0)
        {
            MessageBox.Show(this, "変換するファイルにチェックを入れてください。", "UnicordConverter",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (TargetEncodingCombo.SelectedItem is not EncodingOption target) return;
        var lineEnding = SelectedLineEnding(FileLineEndingCombo);
        bool overwrite = OverwriteRadio.IsChecked == true;
        bool backup = BackupCheck.IsChecked == true;
        string outputFolder = OutputFolderBox.Text.Trim();

        if (!overwrite && string.IsNullOrEmpty(outputFolder))
        {
            MessageBox.Show(this, "出力先フォルダを指定してください。", "UnicordConverter",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // 読み込み文字コードは UI スレッドで確定させておく
        var sources = targets.ToDictionary(t => t, ResolveSourceEncoding);

        SetConverting(true);
        try
        {
            // 1段階目: 全ファイルを変換してメモリ上に用意する
            FileProgress.Maximum = targets.Count * 2;
            FileProgress.Value = 0;
            var progress = new Progress<int>(_ => FileProgress.Value++);
            var jobs = await Task.Run(() => targets.Select(item =>
            {
                var job = PrepareJob(item, sources[item], target, lineEnding, overwrite, outputFolder);
                ((IProgress<int>)progress).Report(1);
                return job;
            }).ToList());

            var lossy = jobs.Where(j => j.Encoded is { UnencodableCount: > 0 }).ToList();
            if (lossy.Count > 0)
            {
                string chars = string.Concat(lossy.SelectMany(j => j.Encoded!.UnencodableChars).Distinct().Take(20));
                var answer = MessageBox.Show(this,
                    $"{lossy.Count} 個のファイルに、{target.DisplayName} で表現できない文字があります。\n" +
                    $"例: {chars}\n\nこれらの文字は \"?\" に置き換えられます。続行しますか?",
                    "変換できない文字", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (answer != MessageBoxResult.Yes)
                {
                    foreach (var j in lossy) j.Item.Status = "中止 (変換できない文字あり)";
                    return;
                }
            }

            // 2段階目: 書き込み
            int done = 0, skipped = 0, failed = 0;
            await Task.Run(() =>
            {
                foreach (var job in jobs)
                {
                    var result = WriteJob(job, overwrite, backup);
                    if (result == WriteOutcome.Done) Interlocked.Increment(ref done);
                    else if (result == WriteOutcome.Skipped) Interlocked.Increment(ref skipped);
                    else Interlocked.Increment(ref failed);
                    ((IProgress<int>)progress).Report(1);
                }
            });

            // 上書きした場合は判定し直す
            if (overwrite)
                await Task.Run(() => { foreach (var job in jobs.Where(j => j.Bytes is not null)) DetectFile(job.Item); });

            FileStatusText.Text = $"完了 {done} 件 / スキップ {skipped} 件 / 失敗 {failed} 件";
            UpdatePreview();
        }
        finally
        {
            SetConverting(false);
        }
    }

    private static ConversionJob PrepareJob(FileItem item, EncodingOption? source, EncodingOption target,
        LineEnding lineEnding, bool overwrite, string outputFolder)
    {
        string outputPath = overwrite ? item.FullPath : BuildOutputPath(item, outputFolder);

        if (source is null)
            return new(item, outputPath, null, item.IsBinary ? "スキップ (バイナリ?)" : "スキップ (文字コード不明)", null);

        try
        {
            byte[] original = File.ReadAllBytes(item.FullPath);
            var decoded = TextConverter.Decode(original, source);
            if (decoded.HadInvalidBytes)
                return new(item, outputPath, null, $"スキップ ({source.DisplayName} として読めないバイトあり)", null);

            string text = TextConverter.NormalizeLineEndings(decoded.Text, lineEnding);
            var encoded = TextConverter.Encode(text, target);

            if (overwrite && encoded.Bytes.AsSpan().SequenceEqual(original))
                return new(item, outputPath, null, "変更なし", encoded);

            return new(item, outputPath, encoded.Bytes, null, encoded);
        }
        catch (Exception ex)
        {
            return new(item, outputPath, null, "エラー: " + ex.Message, null);
        }
    }

    private static string BuildOutputPath(FileItem item, string outputFolder)
    {
        string relative = item.RootDirectory is not null
            ? Path.GetRelativePath(item.RootDirectory, item.FullPath)
            : item.FileName;
        return Path.GetFullPath(Path.Combine(outputFolder, relative));
    }

    private enum WriteOutcome { Done, Skipped, Failed }

    private static WriteOutcome WriteJob(ConversionJob job, bool overwrite, bool backup)
    {
        if (job.Bytes is null)
        {
            job.Item.Status = job.Skip ?? "スキップ";
            return job.Skip?.StartsWith("エラー") == true ? WriteOutcome.Failed : WriteOutcome.Skipped;
        }

        try
        {
            bool samePath = string.Equals(Path.GetFullPath(job.Item.FullPath), job.OutputPath, StringComparison.OrdinalIgnoreCase);
            if ((overwrite || samePath) && backup)
                File.Copy(job.Item.FullPath, job.Item.FullPath + ".bak", overwrite: true);

            Directory.CreateDirectory(Path.GetDirectoryName(job.OutputPath)!);
            File.WriteAllBytes(job.OutputPath, job.Bytes);

            int lost = job.Encoded?.UnencodableCount ?? 0;
            job.Item.Status = lost > 0 ? $"完了 ({lost} 文字を ? に置換)" : (overwrite ? "完了" : "完了 → " + job.OutputPath);
            return WriteOutcome.Done;
        }
        catch (Exception ex)
        {
            job.Item.Status = "エラー: " + ex.Message;
            return WriteOutcome.Failed;
        }
    }

    private void SetConverting(bool converting)
    {
        _isConverting = converting;
        ConvertFilesButton.IsEnabled = !converting;
        FileGrid.IsEnabled = !converting;
        if (converting) FileStatusText.Text = "変換中...";
        Mouse.OverrideCursor = converting ? Cursors.Wait : null;
    }

    private void UpdateFileStatus()
    {
        if (!_initialized || _isConverting) return;
        FileStatusText.Text = _files.Count == 0 ? "ファイルを追加してください" : $"{_files.Count} ファイル";
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;

        // テキスト系のタブにファイルを1つ落とした場合は、そのタブで開く
        if (paths.Length == 1 && File.Exists(paths[0]) && MainTabs.SelectedIndex == 2)
        {
            LoadBytesIntoDecodeTab(paths[0]);
            return;
        }

        MainTabs.SelectedItem = FileTab;
        AddFiles(paths.Where(File.Exists).Select(p => (p, (string?)null)));
        foreach (var dir in paths.Where(Directory.Exists))
            AddFolder(dir);
    }

    // =====================================================================
    // テキスト → バイト列
    // =====================================================================

    private void EncodeInput_Changed(object sender, TextChangedEventArgs e) => UpdateEncodeOutput();
    private void EncodeOption_Changed(object sender, SelectionChangedEventArgs e) => UpdateEncodeOutput();

    private byte[] _lastEncodedBytes = [];

    private void UpdateEncodeOutput()
    {
        if (!_initialized) return;
        if (EncodeEncodingCombo.SelectedItem is not EncodingOption encoding) return;
        var format = EncodeFormatCombo.SelectedValue is ByteFormat f ? f : ByteFormat.HexSpaced;

        string text = TextConverter.NormalizeLineEndings(EncodeInputBox.Text, SelectedLineEnding(EncodeLineEndingCombo));
        var result = TextConverter.Encode(text, encoding);
        _lastEncodedBytes = result.Bytes;

        EncodeOutputBox.Text = ByteFormatter.Format(result.Bytes, format);
        CodePointText.Text = $"{text.EnumerateRunes().Count()} 文字: " + ByteFormatter.CodePoints(text);

        var info = new StringBuilder($"{result.Bytes.Length} バイト");
        if (encoding.WithBom) info.Append($" (BOM {encoding.BomBytes.Length} バイトを含む)");
        if (result.UnencodableCount > 0)
        {
            info.Append($"\n⚠ {encoding.DisplayName} で表現できない文字が {result.UnencodableCount} 個あります (? に置換): ")
                .Append(string.Concat(result.UnencodableChars.Take(30)));
        }
        EncodeInfoText.Text = info.ToString();
        EncodeInfoText.Foreground = result.UnencodableCount > 0 ? System.Windows.Media.Brushes.DarkOrange : System.Windows.Media.Brushes.DimGray;
    }

    private void CopyEncodeOutput_Click(object sender, RoutedEventArgs e) => CopyToClipboard(EncodeOutputBox.Text);

    private void SaveEncodedBytes_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "バイト列をファイルとして保存",
            Filter = "テキストファイル (*.txt)|*.txt|すべてのファイル (*.*)|*.*",
            FileName = "output.txt",
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            File.WriteAllBytes(dialog.FileName, _lastEncodedBytes);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "保存に失敗しました", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // =====================================================================
    // バイト列 → テキスト
    // =====================================================================

    private void DecodeInput_Changed(object sender, TextChangedEventArgs e) => UpdateDecodeOutput();
    private void DecodeOption_Changed(object sender, SelectionChangedEventArgs e) => UpdateDecodeOutput();

    private void UpdateDecodeOutput()
    {
        if (!_initialized) return;
        if (DecodeEncodingCombo.SelectedItem is not EncodingOption selected) return;
        var format = DecodeFormatCombo.SelectedValue is ByteFormat f ? f : ByteFormat.HexSpaced;

        byte[] bytes;
        try
        {
            bytes = ByteFormatter.Parse(DecodeInputBox.Text, format);
        }
        catch (FormatException ex)
        {
            DecodeOutputBox.Clear();
            SetDecodeInfo("⚠ " + ex.Message, warn: true);
            return;
        }

        var encoding = selected;
        string detectedNote = "";
        if (ReferenceEquals(selected, AutoDetect))
        {
            var detected = EncodingDetector.Detect(bytes);
            encoding = detected.Encoding ?? EncodingCatalog.Utf8;
            detectedNote = $"判定: {encoding.DisplayName} ({detected.Note})  ";
        }

        var decoded = TextConverter.Decode(bytes, encoding);
        DecodeOutputBox.Text = decoded.Text;
        SetDecodeInfo(detectedNote + $"{bytes.Length} バイト → {decoded.Text.EnumerateRunes().Count()} 文字" +
                      (decoded.HadInvalidBytes ? $"\n⚠ {encoding.DisplayName} として不正なバイトがあります (� で表示)" : ""),
                      decoded.HadInvalidBytes);
    }

    private void SetDecodeInfo(string text, bool warn)
    {
        DecodeInfoText.Text = text;
        DecodeInfoText.Foreground = warn ? System.Windows.Media.Brushes.DarkOrange : System.Windows.Media.Brushes.DimGray;
    }

    private void LoadBytesIntoDecodeTab(string path)
    {
        try
        {
            byte[] bytes = ReadHead(path, 64 * 1024, out bool truncated);
            var format = DecodeFormatCombo.SelectedValue is ByteFormat f ? f : ByteFormat.HexSpaced;
            DecodeInputBox.Text = ByteFormatter.Format(bytes, format);
            if (truncated) SetDecodeInfo(DecodeInfoText.Text + "\n(ファイルの先頭 64KB のみ読み込みました)", false);
        }
        catch (Exception ex)
        {
            SetDecodeInfo("⚠ " + ex.Message, warn: true);
        }
    }

    private void CopyDecodeOutput_Click(object sender, RoutedEventArgs e) => CopyToClipboard(DecodeOutputBox.Text);

    // =====================================================================
    // 文字化け修復
    // =====================================================================

    private void MojibakeInput_Changed(object sender, TextChangedEventArgs e) => UpdateMojibake();

    private void UpdateMojibake()
    {
        if (!_initialized) return;
        var candidates = MojibakeRepair.FindCandidates(MojibakeInputBox.Text);
        MojibakeGrid.ItemsSource = candidates;
        MojibakeInfoText.Text = MojibakeInputBox.Text.Length == 0
            ? ""
            : candidates.Count == 0 ? "復元候補が見つかりませんでした。" : $"{candidates.Count} 件の候補";
    }

    private void MojibakeGrid_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (MojibakeGrid.SelectedItem is MojibakeCandidate c)
        {
            CopyToClipboard(c.Result);
            MojibakeInfoText.Text = $"コピーしました: {c.Result}";
        }
    }

    // =====================================================================

    private void CopyToClipboard(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        try
        {
            Clipboard.SetText(text);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "コピーに失敗しました", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
