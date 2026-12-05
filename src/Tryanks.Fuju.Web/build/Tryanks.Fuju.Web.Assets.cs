using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

public sealed class FujuDomWebPrepareAssets : Task
{
    public string TemplateHtmlPath { get; set; } = "";
    public string OutputHtmlPath { get; set; } = "";
    public bool WriteHtml { get; set; }
    public string AppTitle { get; set; } = "";
    public ITaskItem[] Fonts { get; set; } = Array.Empty<ITaskItem>();
    public string OutputManifestPath { get; set; } = "";

    public override bool Execute()
    {
        if (WriteHtml && !string.IsNullOrEmpty(TemplateHtmlPath) && !string.IsNullOrEmpty(OutputHtmlPath))
        {
            string template = File.ReadAllText(TemplateHtmlPath, Encoding.UTF8);
            string title = string.IsNullOrWhiteSpace(AppTitle) ? "Application" : AppTitle.Trim();
            string html = template.Replace("__FUJU_APP_TITLE__", WebUtility.HtmlEncode(title));
            WriteIfChanged(OutputHtmlPath, html);
        }

        if (!string.IsNullOrEmpty(OutputManifestPath))
        {
            var urls = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (ITaskItem item in Fonts)
            {
                string fileName = Path.GetFileName(item.ItemSpec);
                if (!string.IsNullOrEmpty(fileName) && seen.Add(fileName))
                    urls.Add("./fuju-fonts/" + fileName);
            }

            var sb = new StringBuilder();
            sb.Append('[');
            for (int i = 0; i < urls.Count; i++)
            {
                if (i > 0)
                    sb.Append(',');
                sb.Append('"');
                foreach (char c in urls[i])
                {
                    if (c == '\\' || c == '"')
                        sb.Append('\\');
                    sb.Append(c);
                }
                sb.Append('"');
            }
            sb.Append("]\n");
            WriteIfChanged(OutputManifestPath, sb.ToString());
        }

        return true;
    }

    private static void WriteIfChanged(string path, string content)
    {
        string dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        if (File.Exists(path) && string.Equals(File.ReadAllText(path, Encoding.UTF8), content, StringComparison.Ordinal))
            return;
        File.WriteAllText(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }
}
