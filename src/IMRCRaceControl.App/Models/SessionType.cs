namespace IMRCRaceControl.Models;

public enum SessionType
{
    Practice,
    Qualifying,
    Race,
    Seeding,
    ClassPractice
}

public static class SessionStage
{
    public static int StageOrder(this SessionType type) => type switch
    {
        SessionType.ClassPractice => -2,
        SessionType.Seeding => -1,
        SessionType.Qualifying => 0,
        SessionType.Race => 1,
        _ => 2
    };
}
