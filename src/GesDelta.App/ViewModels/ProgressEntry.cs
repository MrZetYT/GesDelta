using GesDelta.Core.Models;

namespace GesDelta.App.ViewModels;

public sealed record ProgressEntry(string Time, string Stage, string Message)
{
    public static string StageName(RunStage stage) => stage switch
    {
        RunStage.Started => "Запуск",
        RunStage.LoadingDescription => "Описание",
        RunStage.LoadingPending => "Очередь",
        RunStage.Collecting => "Сбор",
        RunStage.Parsing => "Парсинг",
        RunStage.Detecting => "Сравнение",
        RunStage.Analyzing => "Анализ",
        RunStage.Reviewing => "Проверка",
        RunStage.Committing => "Сохранение",
        RunStage.Finished => "Завершение",
        RunStage.Interrupted => "Прерывание",
        _ => stage.ToString()
    };
}
