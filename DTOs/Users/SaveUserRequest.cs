using System.ComponentModel.DataAnnotations;

namespace FreshMilk.API.DTOs.Users;

public class SaveUserRequest : IValidatableObject
{
    [Required]
    [RegularExpression("^(owner|manager|worker|supplier|consumer)$",
        ErrorMessage = "Role must be owner, manager, worker, supplier, or consumer.")]
    public string UserRole { get; set; } = "consumer";

    [Required, StringLength(100, MinimumLength = 2)]
    public string FullName { get; set; } = string.Empty;

    [Required]
    [RegularExpression(@"^[0-9]{10}$",
        ErrorMessage = "Enter a valid 10-digit mobile number.")]
    public string PhoneNumber { get; set; } = string.Empty;

    [StringLength(128, MinimumLength = 8)]
    [RegularExpression(@"^(?=.*\S).+$",
        ErrorMessage = "Password cannot contain only whitespace.")]
    public string? Password { get; set; }

    [Required, EmailAddress, StringLength(255)]
    public string? Email { get; set; }

    public string? ProfileImageUrl { get; set; }
    public string? Gender { get; set; }
    public DateTime? DateOfBirth { get; set; }
    public string? AddressLine1 { get; set; }
    public string? AddressLine2 { get; set; }
    public string? VillageOrTown { get; set; }
    public string? District { get; set; }
    public string? State { get; set; }
    public string Country { get; set; } = "India";
    public string? Pincode { get; set; }
    public string PreferredLanguage { get; set; } = "ta";

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        var role = UserRole.Trim().ToLowerInvariant();
        if (role is not ("supplier" or "consumer"))
            yield break;

        if (string.IsNullOrWhiteSpace(AddressLine1))
            yield return new ValidationResult(
                "Address line 1 is required for suppliers and consumers.",
                [nameof(AddressLine1)]);
        if (string.IsNullOrWhiteSpace(VillageOrTown))
            yield return new ValidationResult(
                "Village or town is required for suppliers and consumers.",
                [nameof(VillageOrTown)]);
        if (string.IsNullOrWhiteSpace(District))
            yield return new ValidationResult(
                "District is required for suppliers and consumers.",
                [nameof(District)]);
        if (string.IsNullOrWhiteSpace(State))
            yield return new ValidationResult(
                "State is required for suppliers and consumers.",
                [nameof(State)]);
        if (string.IsNullOrWhiteSpace(Pincode))
            yield return new ValidationResult(
                "Pincode is required for suppliers and consumers.",
                [nameof(Pincode)]);
    }
}