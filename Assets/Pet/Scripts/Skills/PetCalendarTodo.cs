using System;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;
using Process = System.Diagnostics.Process;
using ProcessStartInfo = System.Diagnostics.ProcessStartInfo;

/// <summary>
/// Calendar todo tool: create an RFC 5545 .ics event file and hand it to the user's default calendar app
/// (Windows Calendar / new Outlook via the .ics file association, classic Outlook import dialog).
/// Files are kept in persistentDataPath/calendar-todo so the user can also open them manually.
/// </summary>
public static class PetCalendarTodo
{
    public static string Dir
    {
        get { return Path.Combine(Application.persistentDataPath, "calendar-todo"); }
    }

    /// <summary>Create an .ics file for one event and try to open it with the default calendar app.</summary>
    public static bool CreateEvent(string title, string startText, string endText, string description,
                                   string location, int remindMinutes, out string path, out string error)
    {
        path = null;
        error = null;
        title = (title ?? "").Trim();
        if (title.Length == 0) { error = "标题不能为空"; return false; }

        DateTime startLocal;
        if (!TryParseDate(startText, out startLocal))
        {
            error = "开始时间无法识别（请用「2026-12-27 15:00」或「2026-12-27 15:00:00」格式）";
            return false;
        }
        bool allDay = IsDateOnly(startText);
        DateTime endLocal;
        if (string.IsNullOrWhiteSpace(endText))
        {
            endLocal = allDay ? startLocal.AddDays(1) : startLocal.AddHours(1);
        }
        else if (!TryParseDate(endText, out endLocal))
        {
            error = "结束时间无法识别（请用「2026-12-27 16:00」格式）";
            return false;
        }
        if (endLocal <= startLocal) endLocal = allDay ? startLocal.AddDays(1) : startLocal.AddHours(1);

        string uid = Guid.NewGuid().ToString("N") + "@starry-desk-pet";
        var sb = new StringBuilder();
        sb.Append("BEGIN:VCALENDAR\r\n");
        sb.Append("VERSION:2.0\r\n");
        sb.Append("PRODID:-//Starry Desk Pet//Todo Calendar//ZH\r\n");
        sb.Append("CALSCALE:GREGORIAN\r\n");
        sb.Append("METHOD:PUBLISH\r\n");
        sb.Append("BEGIN:VEVENT\r\n");
        sb.Append("UID:").Append(uid).Append("\r\n");
        sb.Append("DTSTAMP:").Append(DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture)).Append("\r\n");
        if (allDay)
        {
            sb.Append("DTSTART;VALUE=DATE:").Append(startLocal.ToString("yyyyMMdd", CultureInfo.InvariantCulture)).Append("\r\n");
            sb.Append("DTEND;VALUE=DATE:").Append(endLocal.ToString("yyyyMMdd", CultureInfo.InvariantCulture)).Append("\r\n");
        }
        else
        {
            sb.Append("DTSTART:").Append(startLocal.ToString("yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture)).Append("\r\n");
            sb.Append("DTEND:").Append(endLocal.ToString("yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture)).Append("\r\n");
        }
        sb.Append("SUMMARY:").Append(EscapeIcs(title)).Append("\r\n");
        if (!string.IsNullOrWhiteSpace(description))
            sb.Append("DESCRIPTION:").Append(EscapeIcs(description.Trim())).Append("\r\n");
        if (!string.IsNullOrWhiteSpace(location))
            sb.Append("LOCATION:").Append(EscapeIcs(location.Trim())).Append("\r\n");
        if (!allDay && remindMinutes > 0)
        {
            sb.Append("BEGIN:VALARM\r\n");
            sb.Append("ACTION:DISPLAY\r\n");
            sb.Append("DESCRIPTION:").Append(EscapeIcs(title)).Append("\r\n");
            sb.Append("TRIGGER:-PT").Append(Math.Min(remindMinutes, 7 * 24 * 60)).Append("M\r\n");
            sb.Append("END:VALARM\r\n");
        }
        sb.Append("END:VEVENT\r\n");
        sb.Append("END:VCALENDAR\r\n");

        try
        {
            if (!Directory.Exists(Dir)) Directory.CreateDirectory(Dir);
            string safe = SafeFileName(title);
            path = Path.Combine(Dir, DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + safe + ".ics");
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        }
        catch (Exception e)
        {
            error = "写待办文件失败：" + e.Message;
            path = null;
            return false;
        }

        // Hand off to the default calendar client. Failure to launch is not fatal: the file
        // exists and can be opened manually, so report it through `error` as a soft notice.
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception e)
        {
            error = "已保存待办文件，但没能自动打开日历应用：" + e.Message;
        }
        return true;
    }

    private static bool IsDateOnly(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return false;
        string t = s.Trim();
        return t.IndexOf(':') < 0 && t.IndexOf('点') < 0;
    }

    private static bool TryParseDate(string s, out DateTime dt)
    {
        dt = default(DateTime);
        if (string.IsNullOrWhiteSpace(s)) return false;
        string t = s.Trim().Replace('T', ' ').Replace('/', '-').Replace('年', '-').Replace('月', '-').Replace("日", "");
        string[] formats =
        {
            "yyyy-M-d H:m", "yyyy-M-d H:m:s", "yyyy-M-d", "M-d H:m", "M-d", "H:m", "H:m:s"
        };
        if (DateTime.TryParseExact(t, formats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out dt))
        {
            if (t.IndexOf(':') >= 0 && dt.Year < 2000)
            {
                var now = DateTime.Now;
                // "15:00" only: today at that time.
                dt = new DateTime(now.Year, now.Month, now.Day, dt.Hour, dt.Minute, dt.Second);
            }
            else if (dt.Year < 2000)
            {
                var now = DateTime.Now;
                dt = new DateTime(now.Year, dt.Month, dt.Day, 0, 0, 0);
            }
            return true;
        }
        if (DateTime.TryParse(t, CultureInfo.GetCultureInfo("zh-CN"), DateTimeStyles.AllowWhiteSpaces, out dt)) return true;
        if (DateTime.TryParse(t, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out dt)) return true;
        return false;
    }

    private static string EscapeIcs(string s)
    {
        return (s ?? "").Replace("\\", "\\\\").Replace(";", "\\;").Replace(",", "\\,")
                         .Replace("\r\n", "\\n").Replace("\n", "\\n").Replace("\r", "\\n");
    }

    private static string SafeFileName(string s)
    {
        foreach (char c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
        s = s.Replace(' ', '_');
        return s.Length > 24 ? s.Substring(0, 24) : s;
    }
}
