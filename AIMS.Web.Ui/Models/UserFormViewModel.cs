using System.ComponentModel.DataAnnotations;
using AIMS.Web.Ui.Validation;

namespace AIMS.Web.Ui.Models;

public class UserFormViewModel
{
    public Guid UserId { get; set; }

    [Required, StringLength(200)]
    public string DisplayName { get; set; } = string.Empty;

    [Required, StrictEmail, StringLength(256)]
    public string Email { get; set; } = string.Empty;

    [StringLength(100)]
    public string? Password { get; set; }

    [Required(ErrorMessage = "Select a role for this account.")]
    [StringLength(100)]
    public string? Role { get; set; }

    public bool IsActive { get; set; } = true;

    public List<long> WarehouseIds { get; set; } = new();
}
