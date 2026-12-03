namespace NetOps.Api.DTOs
{
    public class UpdateProfileDto
    {
        public string? Email { get; set; }
        public string? DisplayName { get; set; }
        public int? Avatar { get; set; }      // 0 Classic, 1 Shield, 2 Server, 3 Bolt
    }
}
