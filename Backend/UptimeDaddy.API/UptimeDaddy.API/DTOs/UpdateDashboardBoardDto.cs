namespace UptimeDaddy.API.DTOs
{
    public record BoardAppearance(string? Title,string? Color,string? Logo,string? Domain,Dictionary<long,string>? Groups);

    public class UpdateDashboardBoardDto
    {
        public BoardAppearance? Profile { get; set; }
        public string Name { get; set; } = string.Empty;
        public bool IsPublished { get; set; }
        public List<DashboardBoardItemUpdateDto> Items { get; set; } = new();
    }
}
