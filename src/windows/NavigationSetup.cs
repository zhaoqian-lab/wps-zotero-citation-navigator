using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using System.Xml;

internal static class NavigationSetup
{
    private const string AddinName = "wps-zotero-navigator";
    private const string VersionText = "1.3.1";
    private const string StartupLink = "WPS 引文跳转.lnk";
    private static readonly Version PackageVersion = new Version(VersionText);
    private static readonly string[] AddinFiles = {
        "index.html", "ribbon.xml", "choose.html", "js/main.js",
        "images/jump-to-reference.png", "images/return-to-citation.png"
    };

    [STAThread]
    private static void Main()
    {
        const string title = "安装 WPS 引文跳转 1.3.1";
        var proceed = MessageBox.Show(
            "安装 WPS 引文跳转和 Ctrl＋单击助手。助手将在当前 Windows 账户登录时启动。\n\n请保存并关闭 WPS 文档，然后点「确定」。",
            title, MessageBoxButtons.OKCancel, MessageBoxIcon.Information);
        if (proceed != DialogResult.OK) return;

        string helper;
        try
        {
            CheckWpsClosed();
            helper = Install(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                             Environment.GetFolderPath(Environment.SpecialFolder.Startup));
        }
        catch (Exception error)
        {
            MessageBox.Show(error.Message, title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            Environment.ExitCode = 1;
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(helper, "--at-sign-in") {
                UseShellExecute = false, CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(helper)
            });
        }
        catch (Exception error)
        {
            MessageBox.Show("文件已安装，Ctrl＋单击助手此次未能启动。重新登录 Windows 后会再次尝试。\n\n" +
                            error.Message, title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            Environment.ExitCode = 2;
            return;
        }

        MessageBox.Show("安装完成。请打开 WPS 文字。若出现加载提示，确认名称是 wps-zotero-navigator 后点「确定」。\n\n在顶部找到「引文跳转」，按安装教程测试。",
                        title, MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private static void CheckWpsClosed()
    {
        foreach (string app in new[] { "wps", "wpp", "et" })
        {
            foreach (Process process in Process.GetProcessesByName(app))
            {
                using (process)
                {
                    if (process.MainWindowHandle != IntPtr.Zero &&
                        (process.MainWindowTitle.Contains("WPS Office") ||
                         process.MainWindowTitle.Contains("WPS 文字") ||
                         process.MainWindowTitle.Contains("WPS 表格") ||
                         process.MainWindowTitle.Contains("WPS 演示")))
                        throw new InvalidOperationException("WPS 仍有窗口打开。请保存并退出 WPS，再运行安装程序。");
                }
            }
        }
    }

    internal static string Install(string profile, string startup)
    {
        if (String.IsNullOrWhiteSpace(profile) || String.IsNullOrWhiteSpace(startup))
            throw new InvalidOperationException("找不到当前用户的 Windows 安装位置。");

        string addons = Path.Combine(profile, "Kingsoft", "wps", "jsaddons");
        string manifestPath = Path.Combine(addons, "publish.xml");
        string folderName = AddinName + "_" + VersionText;
        string helper = Path.Combine(profile, "WpsZoteroNavigator", "GestureBridge.exe");
        var manifest = ReadManifest(manifestPath);
        XmlElement root = manifest.DocumentElement;
        var entries = root.ChildNodes.OfType<XmlElement>().Where(node =>
            node.Name == "jsplugin" && node.GetAttribute("name") == AddinName &&
            node.GetAttribute("type") == "wps").ToList();
        foreach (XmlElement entry in entries)
        {
            Version installed;
            if (Version.TryParse(entry.GetAttribute("version"), out installed) && installed > PackageVersion)
                throw new InvalidOperationException("当前电脑已有更新版本的引文跳转，请保留已安装的版本。");
        }

        XmlElement addon = entries.FirstOrDefault();
        if (addon == null) addon = (XmlElement) root.AppendChild(manifest.CreateElement("jsplugin"));
        addon.SetAttribute("name", AddinName);
        addon.SetAttribute("type", "wps");
        addon.SetAttribute("url", folderName);
        addon.SetAttribute("version", VersionText);
        addon.SetAttribute("enable", "enable_dev");
        addon.SetAttribute("install", "null");
        addon.SetAttribute("customDomain", "");
        addon.RemoveAttribute("versionUrl");
        foreach (XmlElement duplicate in entries.Skip(1)) root.RemoveChild(duplicate);

        var folders = new List<string> { Path.Combine(addons, folderName) };
        if (Directory.Exists(addons))
        {
            // WPS can keep loading a previous directory after a version update.
            foreach (string folder in Directory.GetDirectories(addons, AddinName + "_*"))
            {
                string name = Path.GetFileName(folder);
                Version installed;
                if (Version.TryParse(name.Substring(AddinName.Length + 1), out installed) &&
                    installed < PackageVersion &&
                    (File.GetAttributes(folder) & FileAttributes.ReparsePoint) == 0 &&
                    File.Exists(Path.Combine(folder, "ribbon.xml")) &&
                    File.Exists(Path.Combine(folder, "js", "main.js")))
                    folders.Add(folder);
            }
        }

        byte[] shortcut = BuildShortcut(startup, helper);
        var undo = new List<Action>();
        try
        {
            var payload = AddinFiles.ToDictionary(file => file, file => ReadPayload(file));
            foreach (string folder in folders)
                foreach (string file in AddinFiles)
                    SaveWithRollback(Path.Combine(folder, file), payload[file], undo);

            SaveWithRollback(helper, ReadPayload("GestureBridge.exe"), undo);
            SaveWithRollback(Path.Combine(startup, StartupLink), shortcut, undo);
            if (File.Exists(manifestPath))
            {
                string backup = manifestPath + ".before-" + AddinName + "-" + VersionText;
                if (!File.Exists(backup)) SaveWithRollback(backup, File.ReadAllBytes(manifestPath), undo);
            }
            using (var data = new MemoryStream())
            {
                using (var writer = XmlWriter.Create(data, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true }))
                    manifest.Save(writer);
                SaveWithRollback(manifestPath, data.ToArray(), undo);
            }
            return helper;
        }
        catch (Exception)
        {
            foreach (Action restore in Enumerable.Reverse(undo))
            {
                try { restore(); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            throw;
        }
    }

    private static XmlDocument ReadManifest(string path)
    {
        var doc = new XmlDocument { XmlResolver = null, PreserveWhitespace = true };
        if (File.Exists(path))
        {
            using (var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit }))
                doc.Load(reader);
            if (doc.DocumentElement == null || doc.DocumentElement.Name != "jsplugins")
                throw new InvalidOperationException("WPS 加载项配置格式无法识别，安装未覆盖该配置。");
        }
        else
        {
            doc.AppendChild(doc.CreateXmlDeclaration("1.0", "UTF-8", null));
            doc.AppendChild(doc.CreateElement("jsplugins"));
        }
        return doc;
    }

    private static byte[] BuildShortcut(string startup, string helper)
    {
        Directory.CreateDirectory(startup);
        string pending = Path.Combine(startup, Guid.NewGuid().ToString("N") + ".lnk");
        dynamic shell = null;
        dynamic shortcut = null;
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
            shortcut = shell.CreateShortcut(pending);
            shortcut.TargetPath = helper;
            shortcut.Arguments = "--at-sign-in";
            shortcut.WorkingDirectory = Path.GetDirectoryName(helper);
            shortcut.Description = "WPS 引文跳转 Ctrl＋单击助手";
            shortcut.Save();
            return File.ReadAllBytes(pending);
        }
        finally
        {
            if (shortcut != null) Marshal.FinalReleaseComObject(shortcut);
            if (shell != null) Marshal.FinalReleaseComObject(shell);
            if (File.Exists(pending)) File.Delete(pending);
        }
    }

    private static byte[] ReadPayload(string file)
    {
        using (var input = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload/" + file))
        {
            if (input == null) throw new InvalidOperationException("安装包缺少组件 " + file);
            using (var data = new MemoryStream())
            {
                input.CopyTo(data);
                return data.ToArray();
            }
        }
    }

    private static void SaveWithRollback(string path, byte[] content, List<Action> undo)
    {
        byte[] previous = File.Exists(path) ? File.ReadAllBytes(path) : null;
        if (previous != null && previous.SequenceEqual(content)) return;
        WriteAtomic(path, content);
        undo.Add(delegate {
            if (previous == null) File.Delete(path);
            else WriteAtomic(path, previous);
        });
    }

    private static void WriteAtomic(string path, byte[] content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string pending = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(pending, content);
            if (File.Exists(path)) File.Replace(pending, path, null);
            else File.Move(pending, path);
        }
        finally
        {
            if (File.Exists(pending)) File.Delete(pending);
        }
    }
}