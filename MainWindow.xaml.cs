using Microsoft.Win32;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using MaddenSaveConverter.Convert;
using MaddenSaveConverter.Franchise;
using MaddenSaveConverter.Tdb2;

namespace MaddenSaveConverter;

public partial class MainWindow : Window
{
    // default save locations + bundled templates (shared with CLI)
    static readonly string M26Saves = Cli.M26Saves;
    static readonly string M27Saves = Cli.M27Saves;
    static string TplM26 => Cli.TplM26;
    static string TplM27 => Cli.TplM27;

    readonly List<string> _sourcePaths = new();
    string _manualOutputDir;
    FranchiseEngineClient _engine;
    BgmPlayer _bgm;
    string _studioOrigPath;   // the user's original (never modified)
    string _studioWorkPath;   // temp working copy we read/<-> edit against (scratch copy)
    string _studioOutputPath; // final edited copy (same saves folder, game-eligible name)
    string _studioBackupPath; // verified backup of the original
    readonly List<StudioRow> _teams = new();

    public MainWindow()
    {
        InitializeComponent();
        Log("Football Save Editor");
        Log("----------------------");
        Log($"M26 saves: {M26Saves}");
        Log($"M27 saves: {M27Saves}");
        Log("Franchise schema: supports bundled M27 schemas (including M27 641.1 when present).");
        Log("");
    }

    void Log(string s)
    {
        LogBox.AppendText(s + Environment.NewLine);
        LogBox.ScrollToEnd();
    }

    void BgmToggle_Click(object sender, RoutedEventArgs e)
    {
        _bgm ??= new BgmPlayer();
        _bgm.Toggle();
        BgmToggleBtn.Content = _bgm.IsPlaying ? "â¸ Pause" : "â–¶ Play";
        BgmNow.Text = _bgm.CurrentLabel;
    }

    void BgmSkip_Click(object sender, RoutedEventArgs e)
    {
        _bgm ??= new BgmPlayer();
        _bgm.Skip();
        BgmToggleBtn.Content = _bgm.IsPlaying ? "â¸ Pause" : "â–¶ Play";
        BgmNow.Text = _bgm.CurrentLabel;
    }

    void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Pick save file(s) to convert",
            InitialDirectory = Directory.Exists(M27Saves) ? M27Saves : M26Saves,
            Filter = "Save files (ROSTER-*, CAREERDRAFT-*, CAREER-*)|ROSTER-*;CAREERDRAFT-*;CAREER-*|All files (*.*)|*.*",
            Multiselect = true
        };
        if (dlg.ShowDialog(this) == true)
        {
            _sourcePaths.Clear();
            _sourcePaths.AddRange(dlg.FileNames.Where(File.Exists));
            SourcePathBox.Text = _sourcePaths.Count == 1
                ? _sourcePaths[0]
                : $"{_sourcePaths.Count} files selected";
        }
    }

    void BrowseOutput_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dlg = new OpenFolderDialog
            {
                Title = "Select output folder for converted save files",
                Multiselect = false
            };
            var cur = GetSelectedOutputDir();
            if (!string.IsNullOrWhiteSpace(cur) && Directory.Exists(cur)) dlg.InitialDirectory = cur;
            if (dlg.ShowDialog(this) == true)
                OutputDirBox.Text = dlg.FolderName;
        }
        catch (Exception ex)
        {
            Log("[error] " + ex.Message);
        }
    }

    void ClearOutput_Click(object sender, RoutedEventArgs e)
    {
        OutputDirBox.Text = "";
    }

    void OutputDir_TextChanged(object sender, TextChangedEventArgs e)
    {
        _manualOutputDir = string.IsNullOrWhiteSpace(OutputDirBox?.Text) ? null : OutputDirBox.Text.Trim();
        UpdateOutputNote();
    }

    void SourcePath_TextChanged(object sender, TextChangedEventArgs e)
    {
        DetectPanel.Visibility = Visibility.Collapsed;
        ConvertBtn.IsEnabled = false;
        OutputNote.Text = "";

        // Keep selected sources in sync with the path box:
        // - if the box contains a valid file path, treat it as the selected source (supports browse/paste edits)
        // - if it shows the multi-file summary ("N files selected"), keep existing multi-file selection
        var text = SourcePathBox.Text?.Trim() ?? "";
        if (File.Exists(text))
        {
            if (_sourcePaths.Count != 1 || !string.Equals(_sourcePaths[0], text, StringComparison.OrdinalIgnoreCase))
            {
                _sourcePaths.Clear();
                _sourcePaths.Add(text);
            }
        }
        else if (_sourcePaths.Count == 1 && !string.Equals(_sourcePaths[0], text, StringComparison.OrdinalIgnoreCase))
        {
            // Single-file selection was replaced/cleared in the textbox
            _sourcePaths.Clear();
            return;
        }
        else if (_sourcePaths.Count == 0)
        {
            return;
        }
        // else: multi-file selection summary text -> keep _sourcePaths as-is

        try
        {
            var infos = new List<(string path, string from, string to, string tpl, string kind, string ver, bool toM27)>();
            foreach (var path in _sourcePaths)
            {
                var info = AnalyzeSource(path);
                if (info == null)
                {
                    DetectPanel.Visibility = Visibility.Visible;
                    DetectIcon.Text = "!";
                    DetectText.Text = $"{Path.GetFileName(path)} â€” unsupported or not a recognized FBCHUNKS save (Madden 26/27 roster, draft class, or franchise).";
                    return;
                }
                infos.Add(info.Value);
            }

            bool mixed = infos.Select(i => i.toM27).Distinct().Count() > 1 || infos.Select(i => i.kind).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1;
            var first = infos[0];
            DetectPanel.Visibility = Visibility.Visible;
            DetectIcon.Text = "â–¶";
            if (infos.Count == 1)
                DetectText.Text = $"Detected: {first.from} {first.kind} ({first.ver})   â†’   will convert for {first.to}";
            else if (!mixed)
                DetectText.Text = $"Detected: {infos.Count} files ({first.from} {first.kind})   â†’   will convert for {first.to}";
            else
                DetectText.Text = $"Detected: {infos.Count} files (mixed types/directions) â€” each file will be converted individually based on its detected version/type.";

            ConvertBtn.IsEnabled = infos.Count > 0;
            ConvertBtn.Tag = mixed ? null : first.tpl;
            UpdateOutputNote(infos);
        }
        catch (Exception ex)
        {
            Log("[error] " + ex.Message);
        }
    }

    (string path, string from, string to, string tpl, string kind, string ver, bool toM27)? AnalyzeSource(string path)
    {
        var header = new byte[0x80];
        using (var fs = File.OpenRead(path))
            if (fs.Read(header, 0, header.Length) < 0x2E) return null;

        if (System.Text.Encoding.ASCII.GetString(header, 0, 8) != "FBCHUNKS")
            return null;

        var all = System.Text.Encoding.ASCII.GetString(header, 0, header.Length);
        int end = Array.IndexOf(header, (byte)0, 0x2E);
        string ver = System.Text.Encoding.ASCII.GetString(header, 0x2E, end < 0 ? 40 : end - 0x2E);
        if (all.Contains("Madden-27")) ver = "Madden-27";
        else if (all.Contains("Madden-26")) ver = "Madden-26";

        string fn = Path.GetFileName(path);
        bool isDraft = fn.StartsWith("CAREERDRAFT", StringComparison.OrdinalIgnoreCase);
        bool isFranchise = fn.StartsWith("CAREER-", StringComparison.OrdinalIgnoreCase) && !isDraft;

        string from, to, tpl;
        bool toM27;
        if (ver.Contains("Madden-27"))
        {
            from = "Madden 27"; to = "Madden 26"; toM27 = false;
            tpl = isDraft ? Cli.TplDraftM26 : isFranchise ? Cli.ResolveFranchTpl("M26", "CAREER-TemplateM26", path) : TplM26;
        }
        else if (ver.Contains("Madden-26"))
        {
            from = "Madden 26"; to = "Madden 27"; toM27 = true;
            tpl = isDraft ? Cli.TplDraftM27 : isFranchise ? Cli.ResolveFranchTpl("M27", "CAREER-TemplateM27", path) : TplM27;
        }
        else return null;

        string kind = isDraft ? "draft class" : isFranchise ? "franchise" : "roster";
        return (path, from, to, tpl, kind, ver, toM27);
    }

    string GetSelectedOutputDir() => string.IsNullOrWhiteSpace(OutputDirBox?.Text) ? _manualOutputDir : OutputDirBox.Text.Trim();

    string ResolveOutputDir(bool toM27)
    {
        var manual = GetSelectedOutputDir();
        if (!string.IsNullOrWhiteSpace(manual)) return manual;
        return toM27 ? M27Saves : M26Saves;
    }

    string ResolveOutputPath(string srcPath, bool toM27)
    {
        return Path.Combine(ResolveOutputDir(toM27), Path.GetFileName(srcPath));
    }

    void UpdateOutputNote(List<(string path, string from, string to, string tpl, string kind, string ver, bool toM27)> infos = null)
    {
        if (_sourcePaths.Count == 0) { OutputNote.Text = ""; return; }
        try
        {
            infos ??= _sourcePaths.Select(AnalyzeSource).Where(i => i != null).Select(i => i!.Value).ToList();
            if (infos.Count == 0) { OutputNote.Text = ""; return; }
            var dirs = infos.Select(i => ResolveOutputDir(i.toM27)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (infos.Count == 1)
                OutputNote.Text = $"Output â†’ {ResolveOutputPath(infos[0].path, infos[0].toM27)}";
            else if (dirs.Count == 1)
                OutputNote.Text = $"Output folder â†’ {dirs[0]} ({infos.Count} files, original names preserved)";
            else
                OutputNote.Text = $"Output â†’ default/manual folders by file direction ({infos.Count} files)";
        }
        catch { }
    }

    async void Convert_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            ConvertBtn.IsEnabled = false;
            var sources = _sourcePaths.ToList();
            if (sources.Count == 0 && File.Exists(SourcePathBox.Text)) sources.Add(SourcePathBox.Text);
            if (sources.Count == 0)
            {
                Log("[error] No source file selected.");
                ConvertBtn.IsEnabled = true;
                return;
            }

            bool keepDraftPortraitWhenMissing = KeepDraftPortraitIdsCheck?.IsChecked == true;
            bool keepDraftAssetWhenMissing = KeepDraftAssetNamesCheck?.IsChecked == true;

            int okCount = 0, failCount = 0;
            foreach (var srcPath in sources)
            {
                var info = AnalyzeSource(srcPath);
                if (info == null)
                {
                    Log($"[skip] {srcPath} (unsupported format)");
                    failCount++;
                    continue;
                }

                var (_, _, _, tplPath, kind, _, toM27) = info.Value;
                string outDir = ResolveOutputDir(toM27);
                Directory.CreateDirectory(outDir);
                string outPath = Path.Combine(outDir, Path.GetFileName(srcPath));
                bool isDraft = kind == "draft class";
                bool isFranchise = kind == "franchise";

                Log("");
                Log($"converting: {srcPath}");
                Log($"type:       {kind}");
                Log($"direction:  {(toM27 ? "M26 â†’ M27" : "M27 â†’ M26")}");
                Log($"template:   {tplPath}");
                Log($"output:     {outPath}");
                if (isDraft)
                {
                    Log($"draft options: portraits={(keepDraftPortraitWhenMissing ? "keep source" : "use target template match / generic if missing")}, assets={(keepDraftAssetWhenMissing ? "keep source" : "use target template match / generic if missing")}");
                }

                ConvertResult res = await System.Threading.Tasks.Task.Run(() =>
                {
                    if (isDraft)
                        return toM27 ? DraftConverter.M26ToM27(srcPath, tplPath, outPath, keepDraftPortraitWhenMissing, keepDraftAssetWhenMissing)
                                     : DraftConverter.M27ToM26(srcPath, tplPath, outPath, keepDraftPortraitWhenMissing, keepDraftAssetWhenMissing);
                    if (isFranchise)
                        return toM27 ? FranchiseConverter.M26ToM27(srcPath, tplPath, outPath)
                                     : FranchiseConverter.M27ToM26(srcPath, tplPath, outPath);
                    var src = RosterFile.Load(srcPath);
                    var tpl = RosterFile.Load(tplPath);
                    return toM27
                        ? RosterProfiles.M26ToM27(src, tpl, outPath)
                        : RosterProfiles.M27ToM26(src, tpl, outPath);
                });

                foreach (var l in res.Log) Log("  " + l);

                Log("verify:");
                bool ok = res.Success && ((isDraft || isFranchise) ? File.Exists(outPath) : RosterFile.Verify(outPath, m => Log("  " + m)));
                if (ok)
                {
                    Log($"DONE â†’ {outPath}");
                    okCount++;
                }
                else
                {
                    Log("FAILED verification/conversion for this file");
                    failCount++;
                }
            }

            Log("");
            Log($"Batch complete: {okCount} succeeded, {failCount} failed.");
            if (okCount > 0) Log("Back up your saves before loading converted files in-game!");
            ConvertBtn.IsEnabled = _sourcePaths.Count > 0 || File.Exists(SourcePathBox.Text);
            UpdateOutputNote();
        }
        catch (Exception ex)
        {
            Log("[error] " + ex.Message);
            ConvertBtn.IsEnabled = _sourcePaths.Count > 0 || File.Exists(SourcePathBox.Text);
        }
    }

    // ------------------------------------------------------------------
    // Franchise Studio
    // ------------------------------------------------------------------

    sealed class StudioRow
    {
        public string DisplayName { get; set; }
        public string NickName { get; set; }
        public string AssetName { get; set; }
    }

    FranchiseEngineClient Context => _engine ??= new FranchiseEngineClient();

    void StudioBrowse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Pick a franchise save (a COPY will be edited)",
            InitialDirectory = Directory.Exists(M27Saves) ? M27Saves : M26Saves,
            Filter = "Franchise saves (CAREER-*)|CAREER-*|All files (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) != true) return;
        StudioPathBox.Text = _studioOrigPath = dlg.FileName;
        StudioStatus.Text = "Click OPEN IN STUDIO to inspect this save (as a copy).";
        StudioSaveBtn.IsEnabled = false;
        ExportManifestBtn.IsEnabled = File.Exists(_studioOrigPath);
        TeamGrid.ItemsSource = null;
        _teams.Clear();
    }

    async void StudioOpen_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            StudioOpenBtn.IsEnabled = false;
            if (string.IsNullOrEmpty(_studioOrigPath) || !File.Exists(_studioOrigPath))
            {
                StudioStatus.Text = "Pick a franchise save first.";
                return;
            }
            var fn = Path.GetFileName(_studioOrigPath);
            _studioBackupPath = Path.Combine(Path.Combine(Path.GetTempPath(), "FGT"), fn + ".orig.bak");
            _studioWorkPath = Path.Combine(Path.Combine(Path.GetTempPath(), "FGT"), "work-" + fn);
            Directory.CreateDirectory(Path.GetDirectoryName(_studioWorkPath));

            // Game-eligible output name: must be CAREER-<alphanumeric slot>, no extra
            // punctuation. So we sanitize the original slot name to [A-Za-z0-9] and
            // append "Edited" so it stays loadable: CAREER-2027START -> CAREER-2027STARTEdited.
            _studioOutputPath = EligibleOutputPath();

            StudioStatus.Text = "Introspecting save (making a verified copy)â€¦";
            var intro = await Context.IntrospectAsync(_studioOrigPath, _studioWorkPath, _studioBackupPath);
            string gameYear = intro.GetProperty("gameYear").ToString();
            string gameType = intro.GetProperty("gameType").GetString();
            StudioStatus.Text = $"Opened a copy of {fn} (gameYear {gameYear}, type {gameType}). Edit below, then Save.";

            var team = await ReadTeamsAsync();
            _teams.Clear();
            foreach (var row in team.GetProperty("rows").EnumerateArray())
            {
                _teams.Add(new StudioRow
                {
                    DisplayName = ReadString(row, "DisplayName") ?? "",
                    NickName = ReadString(row, "NickName") ?? "",
                    AssetName = ReadString(row, "AssetName") ?? ""
                });
            }
            TeamGrid.ItemsSource = _teams;

            var season = await ReadTable("SeasonInfo", new[] { "CurrentSeasonYear" });
            if (season.TryGetProperty("rows", out var srows) && srows.GetArrayLength() > 0)
            {
                var r0 = srows[0];
                SeasonYearBox.Text = r0.TryGetProperty("CurrentSeasonYear", out var sy) ? sy.ToString() : "";
            }

            StudioSaveBtn.IsEnabled = true;
            ExportManifestBtn.IsEnabled = true;
        }
        catch (Exception ex)
        {
            StudioStatus.Text = "Error opening save: " + ex.Message;
        }
        finally
        {
            StudioOpenBtn.IsEnabled = true;
        }
    }

    async Task<JsonElement> ReadTeamsAsync() =>
        await Context.ReadTableAsync(_studioWorkPath, _studioWorkPath, "Team",
            new[] { "DisplayName", "NickName", "AssetName" });

    async Task<JsonElement> ReadTable(string tableName, string[] fields) =>
        await Context.ReadTableAsync(_studioWorkPath, _studioWorkPath, tableName, fields);

    async void StudioSave_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            StudioSaveBtn.IsEnabled = false;
            StudioStatus.Text = "Saving changed copyâ€¦";
            var result = await SaveFullAsync();
            int edited = result.GetProperty("edited").GetInt32();
            bool reloaded = result.TryGetProperty("reloadedOk", out var rl) && rl.GetBoolean();
            StudioSaveBtn.IsEnabled = true;
            StudioStatus.Text = $"Saved a copy to your saves folder: {_studioOutputPath}  ({edited} edits, reloaded={reloaded}). Load it in-game to verify.";
        }
        catch (Exception ex)
        {
            StudioStatus.Text = "Error saving copy: " + ex.Message;
            StudioSaveBtn.IsEnabled = true;
        }
    }

    async void ExportManifest_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            ExportManifestBtn.IsEnabled = false;
            var src = !string.IsNullOrWhiteSpace(_studioOrigPath) && File.Exists(_studioOrigPath) ? _studioOrigPath : StudioPathBox.Text;
            if (string.IsNullOrWhiteSpace(src) || !File.Exists(src))
            {
                StudioStatus.Text = "Pick a franchise/roster save first.";
                return;
            }

            var outPath = Path.Combine(Path.GetDirectoryName(src) ?? ".", Path.GetFileName(src) + ".era-manifest.json");
            StudioStatus.Text = "Exporting era manifest...";

            var engineCandidates = new[]
            {
                Path.Combine(AppContext.BaseDirectory, "FranchiseEngine", "engine.mjs"),
                Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "FranchiseEngine", "engine.mjs"),
                @"E:\Game stuff\mods\Repos\Repos\MaddenSaveConverter\FranchiseEngine\engine.mjs",
            };
            var engine = engineCandidates.FirstOrDefault(File.Exists);
            if (engine == null)
            {
                StudioStatus.Text = "Could not find FranchiseEngine\\engine.mjs.";
                return;
            }

            var psi = new System.Diagnostics.ProcessStartInfo("node", $"\"{engine}\" exportManifest --src=\"{src.Replace("\\", "/")}\" --outPath=\"{outPath.Replace("\\", "/")}\"")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var proc = System.Diagnostics.Process.Start(psi);
            if (proc == null) { StudioStatus.Text = "Failed to start node."; return; }
            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            var stderrTask = proc.StandardError.ReadToEndAsync();
            await System.Threading.Tasks.Task.Run(() => proc.WaitForExit(120000));
            var stdout = await stdoutTask;
            var stderr = await stderrTask;
            if (proc.ExitCode != 0)
            {
                StudioStatus.Text = "Manifest export failed: " + (string.IsNullOrWhiteSpace(stderr) ? stdout : stderr);
                return;
            }

            if (File.Exists(outPath))
                StudioStatus.Text = $"Exported era manifest: {outPath}  (load this folder in Era Generator in FAE)";
            else
                StudioStatus.Text = "Manifest export finished but output file was not found. " + stdout;
        }
        catch (Exception ex)
        {
            StudioStatus.Text = "Manifest export failed: " + ex.Message;
        }
        finally
        {
            ExportManifestBtn.IsEnabled = !string.IsNullOrWhiteSpace(StudioPathBox.Text);
        }
    }

    // Build and apply the FULL current state (all team grid edits + season year) from the
    // original to the game-eligible output path in one atomic call, so saves never clobber
    // each other.
    async Task<JsonElement> SaveFullAsync()
    {
        var edits = new List<object>();
        foreach (var t in _teams)
        {
            edits.Add(new { match = new { field = "AssetName", value = t.AssetName }, field = "DisplayName", value = t.DisplayName });
            edits.Add(new { match = new { field = "AssetName", value = t.AssetName }, field = "NickName", value = t.NickName });
        }
        if (int.TryParse(SeasonYearBox.Text, out int seasonYear))
            edits.Add(new { field = "CurrentSeasonYear", value = seasonYear });
        return await Context.EditTableAsync(_studioOrigPath, _studioOutputPath, "Team", edits, _studioBackupPath);
    }

    async void ApplySeason_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            ApplySeasonBtn.IsEnabled = false;
            if (!int.TryParse(SeasonYearBox.Text, out _))
            {
                StudioStatus.Text = "Season year must be a number.";
                return;
            }
            // The season field is saved together with team edits by SaveFullAsync; this just
            // persists everything now.
            var result = await SaveFullAsync();
            int edited = result.GetProperty("edited").GetInt32();
            StudioStatus.Text = $"Saved a copy to your saves folder: {_studioOutputPath}  ({edited} edits). Load it in-game to verify.";
        }
        catch (Exception ex)
        {
            StudioStatus.Text = "Error setting season year: " + ex.Message;
        }
        finally
        {
            ApplySeasonBtn.IsEnabled = true;
            StudioSaveBtn.IsEnabled = true;
        }
    }

    static string ReadString(JsonElement obj, string key)
    {
        if (obj.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String)
            return v.GetString();
        return null;
    }

    // Build a game-eligible output filename in the original's saves folder. In-game
    // franchise saves are only recognized as "CAREER-<alphanumeric slot name>" with NO
    // extra punctuation (no underscore/hyphen/space). We strip everything to letters and
    // digits from the original slot, guard length, and append "Edited".
    string EligibleOutputPath()
    {
        var dir = Path.GetDirectoryName(_studioOrigPath) ?? ".";
        var slot = Path.GetFileNameWithoutExtension(_studioOrigPath);
        int dash = slot.IndexOf('-');
        var name = dash >= 0 ? slot.Substring(dash + 1) : slot;
        var clean = new string(name.Where(char.IsLetterOrDigit).ToArray());
        const int maxSlot = 20;
        if (clean.Length > maxSlot) clean = clean.Substring(0, maxSlot);
        clean += "Edited";
        return Path.Combine(dir, "CAREER-" + clean);
    }

    protected override void OnClosed(EventArgs e)
    {
        try { _bgm?.Stop(); } catch { }
        try { _engine?.Dispose(); } catch { }
        base.OnClosed(e);
    }
}

