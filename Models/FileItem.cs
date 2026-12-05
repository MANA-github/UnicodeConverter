using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using UnicordConverter.Core;

namespace UnicordConverter.Models;

/// <summary>ファイル変換タブの一覧の1行。</summary>
public sealed class FileItem : INotifyPropertyChanged
{
    private bool _isChecked = true;
    private EncodingOption? _detected;
    private string _detectedText = "";
    private string _lineEndingText = "";
    private string _status = "未変換";
    private bool _isBinary;

    public FileItem(string fullPath, string? rootDirectory)
    {
        FullPath = fullPath;
        RootDirectory = rootDirectory;
        var info = new FileInfo(fullPath);
        SizeText = FormatSize(info.Exists ? info.Length : 0);
    }

    public string FullPath { get; }

    /// <summary>フォルダごと追加した場合のルート。出力先でフォルダ構成を保つのに使う。</summary>
    public string? RootDirectory { get; }

    public string FileName => Path.GetFileName(FullPath);
    public string DirectoryName => Path.GetDirectoryName(FullPath) ?? "";
    public string SizeText { get; }

    public bool IsChecked { get => _isChecked; set => Set(ref _isChecked, value); }
    public EncodingOption? Detected { get => _detected; set => Set(ref _detected, value); }
    public string DetectedText { get => _detectedText; set => Set(ref _detectedText, value); }
    public string LineEndingText { get => _lineEndingText; set => Set(ref _lineEndingText, value); }
    public string Status { get => _status; set => Set(ref _status, value); }
    public bool IsBinary { get => _isBinary; set => Set(ref _isBinary, value); }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes / 1024.0 / 1024.0:0.#} MB",
    };
}
