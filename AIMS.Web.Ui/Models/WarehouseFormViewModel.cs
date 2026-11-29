using System.ComponentModel.DataAnnotations;

namespace AIMS.Web.Ui.Models;

public class WarehouseFormViewModel
{
    public long WarehouseId { get; set; }

    [Required, StringLength(50)]
    [RegularExpression(@"^[A-Za-z0-9][A-Za-z0-9_-]*$", ErrorMessage = "Use letters, numbers, hyphens or underscores for the code.")]
    public string Code { get; set; } = string.Empty;

    [Required, StringLength(200)]
    public string Name { get; set; } = string.Empty;

    [StringLength(500)]
    public string? Address { get; set; }

    public bool IsActive { get; set; } = true;
}
