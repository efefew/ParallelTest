internal static class Logger
{
    private static string _logFilePath = "";
    public static void Set(string name)
    {
        if (!Directory.Exists($@".\{name}")) Directory.CreateDirectory($@".\{name}");
        string date = DateTime.Now.ToString("yyyy.MM.dd HH mm");
        _logFilePath = $@".\{name}\{name}_{date}_log.txt";
        Write("Запуск модели");
    }
    /// <summary>
    ///     Создание лога
    /// </summary>
    /// <param name="message">Текст сообщения</param>
    public static void Write(string message)
    {
        message ??= "";
        try
        {
            string timestamp = DateTime.Now.ToString("H:mm:ss");
            string logLine = $"[{timestamp}] {message}";

            using StreamWriter writer = new(_logFilePath, true);
            writer.WriteLine(logLine);
        }
        catch
        {
            // ignored
        }
    }
}