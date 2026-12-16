using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;

public static class Tests
{
    public static TimeSpan TestTime(Action method, int count = 1)
    {
        Stopwatch stopwatch = new();
        stopwatch.Start();
        for (int id = 0; id < count; id++)
            method?.Invoke();
        stopwatch.Stop();
        TimeSpan elapsed = stopwatch.Elapsed;
        Message.Normal($"Метод {method.GetMethodInfo().Name} выполнялся: {elapsed.ToString()} времени и {count} раз");
        return elapsed;
    }

    public static bool TestCorrect<TIn, TOut>(Func<TIn, TOut> method, TIn value, TOut correctAnswer)
    {
        TOut result = method(value);
        if (result.Equals(correctAnswer))
        {
            Message.Done($"{method.GetMethodInfo().Name}({value}) = {result} is correct");
        }
        else
        {
            Message.Error($"{method.GetMethodInfo().Name}({value}) = {result} is wrong, correct {correctAnswer}");
        }
        return result.Equals(correctAnswer);
    }

    public static bool TestCorrect<T1, T2, TOut>(Func<T1, T2, TOut> method, T1 value1, T2 value2, TOut correctAnswer)
    {
        TOut result = method(value1, value2);
        if (!result.Equals(correctAnswer))
            Message.Error($"{method.GetMethodInfo().Name}({value1}, {value2}) = {result} is wrong, correct {correctAnswer}");
        return result.Equals(correctAnswer);
    }
    public static void CompareTestTimes(params Action[] methods)
    {
        if (methods == null || methods.Length == 0)
            return;

        var results = methods
            .Select(m => new
            {
                Name = m.GetMethodInfo().Name,
                Time = TestTime(m, 1)
            })
            .OrderBy(r => r.Time.TotalMilliseconds)
            .ToList();

        var fastest = results[0];
        Message.Done($"Самый быстрый метод: {fastest.Name} ({fastest.Time.TotalMilliseconds:F3} мс)");

        for (int i = 1; i < results.Count; i++)
        {
            var current = results[i];
            double ratio = fastest.Time.TotalMilliseconds > 0
                ? current.Time.TotalMilliseconds / fastest.Time.TotalMilliseconds
                : 0;

            Message.Done($"Метод {fastest.Name} быстрее {current.Name} в {ratio:F2} раз ({current.Time.TotalMilliseconds:F3} мс)");
        }
    }
    public static void CompareTestTimes(int count, params Action[] methods)
    {
        if (methods == null || methods.Length == 0)
            return;

        var results = methods
            .Select(m => new
            {
                Name = m.GetMethodInfo().Name,
                Time = TestTime(m, count)
            })
            .OrderBy(r => r.Time.TotalMilliseconds)
            .ToList();

        var fastest = results[0];
        Message.Done($"Самый быстрый метод: {fastest.Name} ({fastest.Time.TotalMilliseconds:F3} мс)");

        for (int i = 1; i < results.Count; i++)
        {
            var current = results[i];
            double ratio = fastest.Time.TotalMilliseconds > 0
                ? current.Time.TotalMilliseconds / fastest.Time.TotalMilliseconds
                : 0;

            Message.Done($"Метод {fastest.Name} быстрее {current.Name} в {ratio:F2} раз ({current.Time.TotalMilliseconds:F3} мс)");
        }
    }
}