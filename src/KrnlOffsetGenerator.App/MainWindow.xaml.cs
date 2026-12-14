using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using KrnlOffsetGenerator.Core;
using KrnlOffsetGenerator.Generation;
using KrnlOffsetGenerator.Pdb;
using KrnlOffsetGenerator.Remote;
using Microsoft.Win32;

namespace KrnlOffsetGenerator.App;

public partial class MainWindow : Window
{
    private readonly List<BuildExtractionResult> _results = new();
    private readonly Dictionary<string, CheckBox> _offsetChecks = new(StringComparer.Ordinal);
    private readonly Dictionary<int, CheckBox> _buildChecks = new();
    private readonly Dictionary<OffsetCategory, List<CheckBox>> _categoryChildren = new();
    private readonly Dictionary<OffsetCategory, CheckBox> _categorySelectAll = new();
    private IReadOnlyList<OffsetProfile> _profiles = Array.Empty<OffsetProfile>();
    private bool _updatingSelection;

    public MainWindow()
    {
        InitializeComponent();
        BuildBuildList();
        BuildOffsetList();
        OutputPathText.Text = DefaultOutputPath();
        ApplyMode();
        RebuildMatrix();
    }

    private bool Advanced => AdvancedRadio.IsChecked == true;

    private void BuildBuildList()
    {
        foreach (var family in BuildFamilies.Windows11)
        {
            var checkBox = new CheckBox
            {
                Content = family.DisplayName,
                IsChecked = true,
                Margin = new Thickness(0, 0, 0, 6),
                Tag = family
            };
            _buildChecks[family.BuildNumber] = checkBox;
            BuildsPanel.Children.Add(checkBox);
        }
    }

    private void BuildOffsetList()
    {
        var categories = new[]
        {
            OffsetCategory.EProcess,
            OffsetCategory.KProcess,
            OffsetCategory.EThread,
            OffsetCategory.KThread,
            OffsetCategory.KTrapFrame,
            OffsetCategory.Kprcb,
            OffsetCategory.Peb,
            OffsetCategory.MmVadShort,
            OffsetCategory.HandleTable,
            OffsetCategory.ObjectHeader,
            OffsetCategory.Token
        };
        var globalPanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
        var selectAllButton = new Button { Content = "Select all categories", Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(8, 2, 8, 2) };
        selectAllButton.Click += SelectAllCategories_Click;
        var clearAllButton = new Button { Content = "Clear all", Padding = new Thickness(8, 2, 8, 2) };
        clearAllButton.Click += ClearAllCategories_Click;
        globalPanel.Children.Add(selectAllButton);
        globalPanel.Children.Add(clearAllButton);
        OffsetsPanel.Children.Add(globalPanel);
        foreach (var category in categories)
        {
            var definitions = OffsetRegistry.All.Where(d => d.Category == category).ToList();
            var selectAll = new CheckBox
            {
                Tag = category,
                IsThreeState = true,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = $"Select all {CategoryName(category)} offsets"
            };
            selectAll.PreviewMouseLeftButtonDown += CategorySelectAllMouseDown;
            _categorySelectAll[category] = selectAll;
            _categoryChildren[category] = new List<CheckBox>();
            var headerPanel = new StackPanel { Orientation = Orientation.Horizontal };
            headerPanel.Children.Add(selectAll);
            headerPanel.Children.Add(new TextBlock
            {
                Text = CategoryName(category),
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            headerPanel.Children.Add(new TextBlock
            {
                Text = $"({definitions.Count})",
                Foreground = System.Windows.Media.Brushes.Gray,
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            var contentPanel = new StackPanel { Margin = new Thickness(18, 2, 0, 4) };
            foreach (var definition in definitions)
            {
                var checkBox = new CheckBox
                {
                    Content = definition.Tier == OffsetTier.Advanced ? $"{definition.FieldName} (Advanced)" : definition.FieldName,
                    IsChecked = definition.Tier == OffsetTier.Basic,
                    Margin = new Thickness(0, 0, 0, 4),
                    Tag = definition,
                    ToolTip = $"{definition.FieldPath} - {definition.Description}"
                };
                checkBox.Checked += OffsetSelectionChanged;
                checkBox.Unchecked += OffsetSelectionChanged;
                _offsetChecks[definition.Id] = checkBox;
                _categoryChildren[category].Add(checkBox);
                contentPanel.Children.Add(checkBox);
            }
            var expander = new Expander
            {
                Header = headerPanel,
                Content = contentPanel,
                IsExpanded = true,
                Margin = new Thickness(0, 4, 0, 2)
            };
            OffsetsPanel.Children.Add(expander);
        }
    }

    private static string CategoryName(OffsetCategory category) => category switch
    {
        OffsetCategory.EProcess => "EPROCESS",
        OffsetCategory.KProcess => "KPROCESS",
        OffsetCategory.EThread => "ETHREAD",
        OffsetCategory.KThread => "KTHREAD",
        OffsetCategory.KTrapFrame => "KTRAP_FRAME",
        OffsetCategory.Kprcb => "KPRCB",
        OffsetCategory.Peb => "PEB",
        OffsetCategory.MmVadShort => "MMVAD_SHORT",
        OffsetCategory.HandleTable => "HANDLE_TABLE",
        OffsetCategory.ObjectHeader => "OBJECT_HEADER",
        OffsetCategory.Token => "TOKEN",
        _ => category.ToString()
    };

    private IReadOnlyList<OffsetDefinition> SelectedDefinitions()
    {
        return OffsetRegistry.All
            .Where(d => _offsetChecks.TryGetValue(d.Id, out var check) && check.IsChecked == true)
            .Where(d => Advanced || d.Tier == OffsetTier.Basic)
            .ToList();
    }

    private IReadOnlyList<BuildFamily> SelectedFamilies()
    {
        return BuildFamilies.Windows11
            .Where(f => _buildChecks.TryGetValue(f.BuildNumber, out var check) && check.IsChecked == true)
            .ToList();
    }

    private void ModeChanged(object sender, RoutedEventArgs e)
    {
        ApplyMode();
        RebuildMatrix();
    }

    private void ApplyMode()
    {
        if (ModeHint is null || OffsetHint is null)
        {
            return;
        }
        var advanced = AdvancedRadio.IsChecked == true;
        ModeHint.Text = advanced
            ? "Advanced: critical offsets, full matrix and detailed log."
            : "Basic: core offsets only, simplified results.";
        OffsetHint.Text = advanced
            ? "All offsets are selectable. Missing fields are shown in the matrix and reported during generation."
            : "Core offsets are always included in Basic mode. Switch to Advanced for critical offsets.";
        LogGroup.Visibility = advanced ? Visibility.Visible : Visibility.Collapsed;
        _updatingSelection = true;
        try
        {
            foreach (var definition in OffsetRegistry.All)
            {
                if (_offsetChecks.TryGetValue(definition.Id, out var checkBox))
                {
                    if (!advanced && definition.Tier == OffsetTier.Advanced)
                    {
                        checkBox.IsChecked = false;
                        checkBox.IsEnabled = false;
                    }
                    else
                    {
                        checkBox.IsEnabled = true;
                    }
                }
            }
        }
        finally
        {
            _updatingSelection = false;
        }
        RefreshCategorySelectAll();
    }

    private void OffsetSelectionChanged(object sender, RoutedEventArgs e)
    {
        if (_updatingSelection)
        {
            return;
        }
        if (sender is CheckBox { Tag: OffsetDefinition definition })
        {
            UpdateCategorySelectAll(definition.Category);
        }
        RebuildMatrix();
    }

    private void CategorySelectAllMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not CheckBox selectAll || selectAll.Tag is not OffsetCategory category)
        {
            return;
        }
        e.Handled = true;
        ApplyCategorySelection(category, selectAll.IsChecked != true);
    }

    private void ApplyCategorySelection(OffsetCategory category, bool select)
    {
        if (!_categoryChildren.TryGetValue(category, out var children))
        {
            return;
        }
        _updatingSelection = true;
        try
        {
            foreach (var child in children)
            {
                if (child.Tag is OffsetDefinition definition && (Advanced || definition.Tier == OffsetTier.Basic))
                {
                    child.IsChecked = select;
                }
            }
        }
        finally
        {
            _updatingSelection = false;
        }
        UpdateCategorySelectAll(category);
        RebuildMatrix();
    }

    private void UpdateCategorySelectAll(OffsetCategory category)
    {
        if (!_categorySelectAll.TryGetValue(category, out var selectAll) || !_categoryChildren.TryGetValue(category, out var children))
        {
            return;
        }
        var applicable = children
            .Where(child => child.Tag is OffsetDefinition definition && (Advanced || definition.Tier == OffsetTier.Basic))
            .ToList();
        if (applicable.Count == 0)
        {
            selectAll.IsEnabled = false;
            selectAll.IsChecked = false;
            return;
        }
        selectAll.IsEnabled = true;
        var checkedCount = applicable.Count(child => child.IsChecked == true);
        selectAll.IsChecked = checkedCount == applicable.Count ? true : checkedCount == 0 ? false : null;
    }

    private void RefreshCategorySelectAll()
    {
        foreach (var category in _categorySelectAll.Keys)
        {
            UpdateCategorySelectAll(category);
        }
    }

    private void SelectAllCategories_Click(object sender, RoutedEventArgs e)
    {
        ApplyAllCategories(true);
    }

    private void ClearAllCategories_Click(object sender, RoutedEventArgs e)
    {
        ApplyAllCategories(false);
    }

    private void ApplyAllCategories(bool select)
    {
        _updatingSelection = true;
        try
        {
            foreach (var children in _categoryChildren.Values)
            {
                foreach (var child in children)
                {
                    if (child.Tag is OffsetDefinition definition && (Advanced || definition.Tier == OffsetTier.Basic))
                    {
                        child.IsChecked = select;
                    }
                }
            }
        }
        finally
        {
            _updatingSelection = false;
        }
        RefreshCategorySelectAll();
        RebuildMatrix();
    }

    private async void RunButton_Click(object sender, RoutedEventArgs e)
    {
        var definitions = SelectedDefinitions();
        var families = SelectedFamilies();
        if (definitions.Count == 0)
        {
            StatusText.Text = "Select at least one offset.";
            return;
        }
        if (families.Count == 0)
        {
            StatusText.Text = "Select at least one Windows 11 build.";
            return;
        }
        RunButton.IsEnabled = false;
        GenerateButton.IsEnabled = false;
        _results.Clear();
        _profiles = Array.Empty<OffsetProfile>();
        PreviewText.Clear();
        Progress.Value = 0;
        var source = new WinbindexSource();
        var downloader = new FileDownloader();
        var symbolDownloader = new SymbolDownloader();
        var index = 0;
        foreach (var family in families)
        {
            index++;
            var result = new BuildExtractionResult { Family = family, Status = "Running" };
            _results.Add(result);
            Log($"[{family.VersionLabel} {family.BuildNumber}] Querying Winbindex kernel index");
            try
            {
                var update = await source.FindLatestAsync(family, CancellationToken.None);
                Log($"[{family.VersionLabel}] Latest kernel binary {update.FileVersion} ({update.Kb})");
                var buildDirectory = CachePaths.BuildDirectory(family.BuildNumber, family.VersionLabel, update.Kb);
                var kernelPath = Path.Combine(buildDirectory, "ntoskrnl.exe");
                var progress = new GuiProgress((percent, message) =>
                {
                    Progress.Value = percent;
                    StatusText.Text = $"[{family.VersionLabel}] {message}";
                });
                await downloader.DownloadAsync(update.DownloadUrl, kernelPath, progress, CancellationToken.None);
                var hash = FileDownloader.ComputeSha256(kernelPath);
                if (!string.Equals(hash, update.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException($"Kernel binary hash mismatch, expected {update.Sha256}, got {hash}");
                }
                Log($"[{family.VersionLabel}] Kernel binary verified sha256={hash}");
                var peInfo = PeInspector.Parse(kernelPath);
                if (!peInfo.IsX64)
                {
                    throw new InvalidOperationException($"Kernel image is not x64 (machine 0x{peInfo.Machine:X})");
                }
                Log($"[{family.VersionLabel}] Kernel {peInfo.FileVersion} PDB {peInfo.PdbName} {peInfo.PdbGuidAge}");
                var pdbPath = await symbolDownloader.GetPdbAsync(peInfo, progress, CancellationToken.None);
                var selected = definitions;
                var offsets = await Task.Run(() =>
                {
                    using var extractor = new PdbTypeExtractor();
                    return extractor.Extract(kernelPath, pdbPath, selected);
                });
                var profile = new OffsetProfile
                {
                    Label = family.ProfileLabel,
                    Kb = update.Kb,
                    ReleaseVersion = $"{family.BuildNumber}.{peInfo.Revision}",
                    BuildNumber = (uint)family.BuildNumber,
                    Revision = peInfo.Revision,
                    Architecture = "x64",
                    PdbSignature = peInfo.PdbGuidAge,
                    SourceTitle = update.Title,
                    Offsets = offsets
                };
                result.Profile = profile;
                var found = selected.Count(d => offsets.TryGetValue(d.Id, out var value) && value is not null);
                result.Status = $"OK {found}/{selected.Count} offsets";
                Log($"[{family.VersionLabel}] Extracted {found}/{selected.Count} selected offsets");
            }
            catch (Exception ex)
            {
                result.Status = "Failed";
                result.Messages.Add(ex.Message);
                Log($"[{family.VersionLabel}] ERROR {ex.Message}");
                StatusText.Text = $"[{family.VersionLabel}] Failed: {ex.Message}";
            }
            Progress.Value = index * 100 / families.Count;
            RebuildMatrix();
        }
        _profiles = ProfileBuilder.BuildProfiles(_results);
        RebuildMatrix();
        var succeeded = _results.Count(r => r.Profile is not null);
        StatusText.Text = $"Extraction finished: {succeeded}/{families.Count} builds succeeded. Select offsets and generate the header.";
        Log($"Extraction finished: {succeeded}/{families.Count} builds succeeded");
        RunButton.IsEnabled = true;
        GenerateButton.IsEnabled = _profiles.Count > 0;
    }

    private void GenerateButton_Click(object sender, RoutedEventArgs e)
    {
        var definitions = SelectedDefinitions();
        if (_profiles.Count == 0)
        {
            StatusText.Text = "Run extraction before generating the header.";
            return;
        }
        if (definitions.Count == 0)
        {
            StatusText.Text = "Select at least one offset.";
            return;
        }
        try
        {
            var generated = CodeGenerator.Generate(_profiles, definitions);
            PreviewText.Text = generated.Content;
            var outputPath = OutputPathText.Text.Trim();
            if (string.IsNullOrEmpty(outputPath))
            {
                StatusText.Text = "Output path is empty.";
                return;
            }
            var directory = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
            File.WriteAllText(outputPath, generated.Content);
            foreach (var warning in generated.Warnings)
            {
                Log($"WARNING {warning}");
            }
            StatusText.Text = $"Header written to {outputPath} ({_profiles.Count} profiles, {definitions.Count} offsets, {generated.Warnings.Count} warnings)";
            Log($"Header written to {outputPath}");
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Generation failed: {ex.Message}";
            Log($"ERROR generation failed: {ex.Message}");
        }
    }

    private void BrowseButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Filter = "C header (*.h)|*.h|All files (*.*)|*.*",
            FileName = "KRNLOffsets.h",
            InitialDirectory = Directory.Exists(Path.GetDirectoryName(OutputPathText.Text)) ? Path.GetDirectoryName(OutputPathText.Text) : AppContext.BaseDirectory
        };
        if (dialog.ShowDialog() == true)
        {
            OutputPathText.Text = dialog.FileName;
        }
    }

    private void RebuildMatrix()
    {
        if (MatrixPanel is null)
        {
            return;
        }
        MatrixPanel.Children.Clear();
        var definitions = SelectedDefinitions();
        if (_results.Count == 0)
        {
            MatrixPanel.Children.Add(new TextBlock
            {
                Text = Advanced
                    ? "No results yet. Select builds and offsets, then run Download && Extract. Each cell shows the PDB offset for that build."
                    : "No results yet. Select builds, then run Download && Extract.",
                TextWrapping = TextWrapping.Wrap,
                Foreground = System.Windows.Media.Brushes.Gray
            });
            return;
        }
        var grid = new Grid();
        var columns = definitions.Count + 2;
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        foreach (var _ in definitions)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(88) });
        }
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        AddCell(grid, 0, 0, "Build", true);
        for (var c = 0; c < definitions.Count; c++)
        {
            var definition = definitions[c];
            AddCell(grid, 0, c + 1, definition.FieldName, true, definition.FieldPath);
        }
        AddCell(grid, 0, columns - 1, "Status", true);
        var rowIndex = 1;
        foreach (var result in _results.OrderBy(r => r.Family.BuildNumber))
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = result.Profile is null
                ? $"{result.Family.VersionLabel} ({result.Family.BuildNumber})"
                : $"{result.Family.VersionLabel} ({result.Family.BuildNumber})\n{result.Profile.ReleaseVersion} {result.Profile.Kb}";
            AddCell(grid, rowIndex, 0, label, false);
            for (var c = 0; c < definitions.Count; c++)
            {
                var definition = definitions[c];
                var value = result.Profile is not null && result.Profile.Offsets.TryGetValue(definition.Id, out var offset) ? offset : null;
                AddCell(grid, rowIndex, c + 1, value is null ? "—" : $"0x{value.Value:X}", false);
            }
            var status = result.Profile is null ? $"Failed: {string.Join(" ", result.Messages)}" : result.Status;
            AddCell(grid, rowIndex, columns - 1, status, false);
            rowIndex++;
        }
        MatrixPanel.Children.Add(grid);
    }

    private static void AddCell(Grid grid, int row, int column, string text, bool header, string? toolTip = null)
    {
        var cell = new TextBlock
        {
            Text = text,
            FontWeight = header ? FontWeights.Bold : FontWeights.Normal,
            FontSize = header ? 11 : 12,
            Margin = new Thickness(4, 3, 4, 3),
            TextWrapping = TextWrapping.Wrap,
            ToolTip = toolTip
        };
        Grid.SetRow(cell, row);
        Grid.SetColumn(cell, column);
        grid.Children.Add(cell);
    }

    private void Log(string message)
    {
        var line = $"{DateTime.Now:HH:mm:ss} {message}";
        if (LogBox is not null)
        {
            LogBox.AppendText(line + Environment.NewLine);
            LogBox.ScrollToEnd();
        }
        StatusText.Text = message;
    }

    private static string DefaultOutputPath()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "KrnlOffsetGenerator.sln")) || File.Exists(Path.Combine(directory.FullName, "KrnlOffsetGenerator.slnx")))
            {
                return Path.Combine(directory.FullName, "output", "KRNLOffsets.h");
            }
            directory = directory.Parent;
        }
        return Path.Combine(AppContext.BaseDirectory, "output", "KRNLOffsets.h");
    }

    private sealed class GuiProgress : IDownloadProgress
    {
        private readonly Action<int, string> _callback;

        public GuiProgress(Action<int, string> callback)
        {
            _callback = callback;
        }

        public void Report(int percent, string message)
        {
            _callback(percent, message);
        }
    }
}
