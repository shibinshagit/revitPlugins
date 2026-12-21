using System.Text;
using Autodesk.Revit.DB;

namespace UQ.Revit;

/// <summary>A text log per command run in the project folder: command, user, time, design file, version and every warning.</summary>
public sealed class Log : IDisposable
{
    readonly StringBuilder _sb = new();
    readonly string _path;
    readonly string _command;
    public string Result { get; set; } = "cancelled";
    public string FilePath => _path;

    public Log(Document doc, string command)
    {
        _command = command;
        string folder = !string.IsNullOrEmpty(doc.PathName) ? Path.GetDirectoryName(doc.PathName)! :
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UNIQUBE", "UQBuilder", "logs");
        string name = !string.IsNullOrEmpty(doc.PathName) ? Path.GetFileNameWithoutExtension(doc.PathName) : "unsaved";
        _path = Path.Combine(folder, $"{name}_UQBuilder.log");
        Line($"=== {command}  {DateTime.Now:yyyy-MM-dd HH:mm:ss}  user {Environment.UserName}  UQ Builder {App.Version}  Revit {doc.Application.VersionNumber}");
        Line($"model: {(string.IsNullOrEmpty(doc.PathName) ? doc.Title : doc.PathName)}");
    }

    public void Line(string text) => _sb.AppendLine(text);

    public void Dispose()
    {
        Line($"result: {Result}");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.AppendAllText(_path, _sb.ToString() + Environment.NewLine);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
