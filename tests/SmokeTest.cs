using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

internal static class SmokeTest
{
    private static void Expect(bool condition, string description)
    {
        if (!condition) throw new Exception(description);
    }

    private static void Write(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, "valid content");
    }

    [STAThread]
    public static int Main(string[] args)
    {
        string basePath = Path.Combine(Path.GetTempPath(), "ArchiveInspectorTest_" + Guid.NewGuid().ToString("N"));
        try
        {
            string archive = Path.Combine(basePath, "project");
            string needs = Path.Combine(archive, "01.筹备资料", "2.需求");
            string raw = Path.Combine(archive, "02.原始素材");
            string edit = Path.Combine(archive, "06.剪辑工程", "1 剪映工程");
            string final = Path.Combine(archive, "10.输出成品");
            foreach (string folder in new[] { needs, raw, edit, final }) Directory.CreateDirectory(folder);
            string shortcut = Path.Combine(basePath, "project.lnk");
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            dynamic link = shell.CreateShortcut(shortcut);
            link.TargetPath = archive;
            link.Save();

            bool[] all = { true, true, true, true, false };
            var empty = ArchiveInspector.Inspector.Scan(shortcut, all, true, System.Threading.CancellationToken.None);
            Expect(empty.Error == null && empty.Missing == "需求、输出成品、原始素材、工程文件", "Empty archive check failed: " + empty.Missing + " " + empty.Error);
            Expect(ArchiveInspector.Inspector.MissingFolderPath(archive, "需求") == needs, "Demand folder copy path failed.");
            Expect(ArchiveInspector.Inspector.MissingFolderPath(archive, "输出成品") == final, "Output folder copy path failed.");
            Expect(ArchiveInspector.Inspector.MissingFolderPath(archive, "工程文件") == Path.Combine(archive, "06.剪辑工程"), "Project folder copy path failed.");

            Write(Path.Combine(needs, "需求.xlsx"));
            Write(Path.Combine(final, "交付.mp4"));
            Write(Path.Combine(edit, "模板（改名）.prproj"));
            Write(Path.Combine(final, "历史文件", "旧版.mp4"));
            var partial = ArchiveInspector.Inspector.Scan(shortcut, all, true, System.Threading.CancellationToken.None);
            Expect(partial.Missing == "原始素材、工程文件", "Template exclusion failed: " + partial.Missing);

            string rawTarget = Path.Combine(basePath, "footage");
            Directory.CreateDirectory(rawTarget);
            dynamic rawLink = shell.CreateShortcut(Path.Combine(raw, "拍摄素材.lnk"));
            rawLink.TargetPath = rawTarget;
            rawLink.Save();
            Write(Path.Combine(edit, "真实工程", "draft_content.json"));
            var linked = ArchiveInspector.Inspector.Scan(shortcut, all, true, System.Threading.CancellationToken.None);
            Expect(linked.Error == null && linked.Missing == "", "Valid material link check failed: " + linked.Missing + " " + linked.Error);
            var strict = ArchiveInspector.Inspector.Scan(shortcut, all, false, System.Threading.CancellationToken.None);
            Expect(strict.Missing == "原始素材", "Strict material check failed: " + strict.Missing);

            File.Delete(Path.Combine(edit, "真实工程", "draft_content.json"));
            Write(Path.Combine(archive, "07.包装工程", "实际包装.aep"));
            var afterEffects = ArchiveInspector.Inspector.Scan(shortcut, all, true, System.Threading.CancellationToken.None);
            Expect(afterEffects.Missing == "", "After Effects project check failed: " + afterEffects.Missing);

            File.Delete(Path.Combine(final, "交付.mp4"));
            var historyOnly = ArchiveInspector.Inspector.Scan(shortcut, all, true, System.Threading.CancellationToken.None);
            Expect(historyOnly.Missing == "输出成品", "History-only output check failed: " + historyOnly.Missing);

            string brokenShortcut = Path.Combine(basePath, "broken.lnk");
            dynamic broken = shell.CreateShortcut(brokenShortcut);
            broken.TargetPath = Path.Combine(basePath, "missing-folder");
            broken.Save();
            var unreadable = ArchiveInspector.Inspector.Scan(brokenShortcut, all, true, System.Threading.CancellationToken.None);
            Expect(!string.IsNullOrEmpty(unreadable.Error), "Broken shortcut should be unreadable.");
            System.Threading.Tasks.Task.Run(() => ArchiveInspector.Inspector.UpdateShortcutTarget(brokenShortcut, archive)).GetAwaiter().GetResult();
            var corrected = ArchiveInspector.Inspector.Scan(brokenShortcut, all, true, System.Threading.CancellationToken.None);
            Expect(string.IsNullOrEmpty(corrected.Error) && corrected.Missing == "输出成品", "Corrected shortcut should rescan: " + corrected.Error + " " + corrected.Missing);

            string whitelistPath = Path.Combine(basePath, "settings", "whitelist.txt");
            var whitelist = new ArchiveInspector.WhitelistStore(whitelistPath);
            whitelist.Add(shortcut, new[] { "输出成品" });
            var filtered = whitelist.Visible(historyOnly);
            Expect(filtered == null, "Fully whitelisted missing result should be hidden.");
            var otherShortcut = whitelist.Visible(corrected);
            Expect(otherShortcut != null && otherShortcut.Missing == "输出成品", "Whitelist must stay scoped to one shortcut.");
            var persisted = new ArchiveInspector.WhitelistStore(whitelistPath);
            Expect(persisted.Contains(shortcut, "输出成品"), "Whitelist should persist across launches.");
            persisted.Remove(new[] { new ArchiveInspector.WhitelistEntry { Shortcut = shortcut, Category = "输出成品" } });
            Expect(persisted.Visible(historyOnly) != null, "Removed whitelist item should become visible again.");
            persisted.Add(shortcut, new[] { "需求" });
            var partiallyMissing = new ArchiveInspector.ScanResult { Shortcut = shortcut, Missing = "需求、工程文件" };
            Expect(persisted.Visible(partiallyMissing).Missing == "工程文件", "Whitelist must only hide selected categories.");
            var stillUnreadable = new ArchiveInspector.ScanResult { Shortcut = shortcut, Error = "网络不可访问", Missing = "需求" };
            Expect(persisted.Visible(stillUnreadable).Error == "网络不可访问", "Unreadable results must remain visible.");

            string requestSide = Path.Combine(basePath, "04 其他需求-新版", "客户项目");
            Write(Path.Combine(requestSide, "需求.xlsx"));
            Write(Path.Combine(requestSide, "成品交付", "交付.mp4"));
            string sideLink = Path.Combine(basePath, "request-side.lnk");
            dynamic sideShortcut = shell.CreateShortcut(sideLink);
            sideShortcut.TargetPath = requestSide;
            sideShortcut.Save();
            var sideResult = ArchiveInspector.Inspector.Scan(sideLink, all, true, System.Threading.CancellationToken.None);
            Expect(sideResult.Error == null && sideResult.Missing == null && sideResult.NonstandardReason.Contains("需求方"), "Demand-side folder should be nonstandard.");
            Expect(persisted.Visible(sideResult).NonstandardReason == sideResult.NonstandardReason, "Nonstandard results must not be hidden by the missing-content whitelist.");

            string unknown = Path.Combine(basePath, "unknown");
            Directory.CreateDirectory(Path.Combine(unknown, "资料"));
            string unknownLink = Path.Combine(basePath, "unknown.lnk");
            dynamic unknownShortcut = shell.CreateShortcut(unknownLink);
            unknownShortcut.TargetPath = unknown;
            unknownShortcut.Save();
            var unknownResult = ArchiveInspector.Inspector.Scan(unknownLink, all, true, System.Threading.CancellationToken.None);
            Expect(unknownResult.NonstandardReason.Contains("无法识别"), "Unrecognized folder should be separated.");

            string incomplete = Path.Combine(basePath, "incomplete");
            Write(Path.Combine(incomplete, "10.输出成品", "完成.mp4"));
            string incompleteLink = Path.Combine(basePath, "incomplete.lnk");
            dynamic incompleteShortcut = shell.CreateShortcut(incompleteLink);
            incompleteShortcut.TargetPath = incomplete;
            incompleteShortcut.Save();
            var incompleteResult = ArchiveInspector.Inspector.Scan(incompleteLink, all, true, System.Threading.CancellationToken.None);
            Expect(incompleteResult.NonstandardReason == null && incompleteResult.Missing.Contains("工程文件"), "Incomplete archive should remain in missing-content results.");

            var directSource = new ArchiveInspector.InspectionSource { Path = archive, IsShortcut = false };
            var directResult = ArchiveInspector.Inspector.Scan(directSource, all, true, System.Threading.CancellationToken.None);
            Expect(!directResult.IsShortcut && directResult.Target == archive && directResult.Missing == "输出成品", "Direct folder scan should use the folder address without a shortcut.");
            var directSide = ArchiveInspector.Inspector.Scan(new ArchiveInspector.InspectionSource { Path = requestSide, IsShortcut = false }, all, true, System.Threading.CancellationToken.None);
            Expect(!directSide.IsShortcut && directSide.NonstandardReason.Contains("需求方"), "Direct folder should use the same classification rules.");
            string unavailableFolder = Path.Combine(basePath, "unavailable");
            var unavailable = ArchiveInspector.Inspector.Scan(new ArchiveInspector.InspectionSource { Path = unavailableFolder, IsShortcut = false }, all, true, System.Threading.CancellationToken.None);
            Expect(!string.IsNullOrEmpty(unavailable.Error) && unavailable.Target == unavailableFolder, "Unavailable direct folder should retain its address in unreadable results.");

            using (var form = new ArchiveInspector.MainForm())
            {
                var data = new DataObject();
                data.SetData(DataFormats.FileDrop, new[] { archive, requestSide, sideLink });
                var drag = new DragEventArgs(data, 0, 0, 0, DragDropEffects.Copy, DragDropEffects.Copy);
                typeof(ArchiveInspector.MainForm).GetMethod("OnDragDrop", BindingFlags.Instance | BindingFlags.NonPublic,
                    null, new[] { typeof(object), typeof(DragEventArgs) }, null).Invoke(form, new object[] { form, drag });
                var imported = (System.Collections.Generic.List<ArchiveInspector.InspectionSource>)typeof(ArchiveInspector.MainForm)
                    .GetField("sources", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(form);
                Expect(imported.Count == 3 && imported.Count(x => !x.IsShortcut) == 2 && imported.Count(x => x.IsShortcut) == 1,
                    "Mixed drag import should add each folder as a direct source and preserve .lnk files.");
            }

            foreach (string path in args)
            {
                var result = Directory.Exists(path)
                    ? ArchiveInspector.Inspector.Scan(new ArchiveInspector.InspectionSource { Path = path, IsShortcut = false }, all, true, System.Threading.CancellationToken.None)
                    : ArchiveInspector.Inspector.Scan(path, all, true, System.Threading.CancellationToken.None);
                Console.WriteLine(Path.GetFileName(path) + " => " + (result.Error ?? result.NonstandardReason ?? (string.IsNullOrEmpty(result.Missing) ? "齐全" : result.Missing)));
            }
            Console.WriteLine("PASS");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        finally { try { Directory.Delete(basePath, true); } catch { } }
    }
}
