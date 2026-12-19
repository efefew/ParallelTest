internal static class Message
{
    public static void Normal()
    {
        Console.WriteLine();
    }
    public static void Normal(string message)
    {
        Console.WriteLine(message);
    }
    public static void Log(string message)
    {
        Console.WriteLine(message);
        Logger.Write(message);
    }
    public static void Warning(string message)
    {
        Console.ForegroundColor = ConsoleColor.Yellow;
        Console.WriteLine(message);
        Console.ResetColor();
    }
    public static void Done(string message)
    {
        Console.ForegroundColor = ConsoleColor.Green;
        Console.WriteLine(message);
        Console.ResetColor();
    }
    public static void Error(string message)
    {
        Console.ForegroundColor = ConsoleColor.Red;
        Console.WriteLine(message);
        Console.ResetColor();
    }
}