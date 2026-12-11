internal static class PlanetMinerUiNames
{
    internal static string Building(string displayName, string fallback = "건물") => displayName switch
    {
        "Belt" => "벨트",
        "Miner" => "채굴기",
        "Crafter" => "제작기",
        "Storage" => "창고",
        "PowerPole" => "전신주",
        "Splitter" => "분배기",
        "Merger" => "합류기",
        "CoalGenerator" => "석탄 발전기",
        "DroneStation" => "드론 정거장",
        "ResearchBuilding" => "연구 시설",
        "MainFacility" => "주 시설",
        "" => fallback,
        _ => displayName
    };
}
