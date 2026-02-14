using System.ComponentModel.DataAnnotations;

namespace MiniUms.Api.Models;

public class MessageRequest
{
    [Required]
    public string Type { get; set; } = string.Empty;

    [Required]
    public string Recipient { get; set; } = string.Empty;

    [Required]
    [MaxLength(1000)]
    public string Content { get; set; } = string.Empty;
}
