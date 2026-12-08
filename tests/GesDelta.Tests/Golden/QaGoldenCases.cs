using GesDelta.Core.Enums;
using GesDelta.Core.Models;

namespace GesDelta.Tests.Golden;

public sealed record QaGoldenCase(
    string Question, QaQuestionType Type, QaDateRange? Period,
    string? RussianStem = null, string? EnglishStem = null);

public static class QaGoldenCases
{
    public static readonly DateOnly Today = new(2026, 10, 9);

    public static IEnumerable<TestCaseData> All()
    {
        yield return Case(1, new("Что с последнего раза поменялось в гибридных интеллектуальных системах?", QaQuestionType.WhatChanged, null));
        yield return Case(2, new("Что нового за месяц?", QaQuestionType.WhatChanged, new(new(2026, 9, 9), Today)));
        yield return Case(3, new("Какие продвижения по нейросимвольным системам за последнюю неделю?", QaQuestionType.WhatChanged, new(new(2026, 10, 2), Today), "нейросимвольн", "neurosymbolic"));
        yield return Case(4, new("Что изменилось по квантовым вычислениям?", QaQuestionType.WhatChanged, null, "квантов", "quantum"));
        yield return Case(5, new("Когда впервые появилось понятие «нейросимвольный»?", QaQuestionType.WhenFirst, null, "нейросимвольн", "neurosymbolic"));
        yield return Case(6, new("Когда в данных впервые встретился граф знаний?", QaQuestionType.WhenFirst, null, "графзнан", "knowledgegraph"));
        yield return Case(7, new("Что такое нейросимвольная система?", QaQuestionType.Explain, null, "нейросимвольн", "neurosymbolic"));
        yield return Case(8, new("Объясни, что такое экспертная система", QaQuestionType.Explain, null, "экспертн", "expertsystem"));
        yield return Case(9, new("А когда это было?", QaQuestionType.Unknown, null));
        yield return Case(10, new("Кто сейчас президент США?", QaQuestionType.Unknown, null));
    }

    private static TestCaseData Case(int number, QaGoldenCase value) =>
        new TestCaseData(value).SetName($"QaGolden_{number:00}_{value.Type}");
}
