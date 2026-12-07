namespace KeyHop.Core;

public sealed class AppSettingsStore(string path)
{
    public static AppSettingsStore ForCurrentUser()
    {
        string folder = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrEmpty(folder))
            throw new InvalidOperationException("無法取得目前使用者的本機設定目錄。");
        return new(Path.Combine(folder, "KeyHop", "settings.json"));
    }

    // Returns defaults when the file is missing or unreadable so a bad file cannot block startup.
    public AppSettings Load()
    {
        try
        {
            return AppSettings.Parse(File.Exists(path) ? File.ReadAllText(path) : null);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new();
        }
    }

    public void Save(AppSettings settings)
    {
        if (settings.Validate() is { } error)
            throw new ArgumentException(error, nameof(settings));
        string folder = Path.GetDirectoryName(path) ?? throw new InvalidOperationException("設定路徑無效。");
        Directory.CreateDirectory(folder);
        string temporary = path + ".tmp";
        File.WriteAllText(temporary, settings.ToJson());
        File.Move(temporary, path, overwrite: true);
    }
}
