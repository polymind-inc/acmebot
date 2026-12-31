using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace Acmebot.App.Models;

public sealed class CertificateKeyPolicy : IValidatableObject
{
    [JsonPropertyName("keyType")]
    [Required]
    [RegularExpression("^(RSA|RSA-HSM|EC|EC-HSM)$")]
    public string KeyType { get; set; } = "";

    [JsonPropertyName("keySize")]
    public int? KeySize { get; set; }

    [JsonPropertyName("keyCurveName")]
    public string? KeyCurveName { get; set; }

    internal int? CurveSize => KeyCurveName switch
    {
        "P-256" or "P-256K" => 256,
        "P-384" => 384,
        "P-521" => 521,
        _ => null
    };

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (KeyType is "RSA" or "RSA-HSM")
        {
            if (KeySize is not (2048 or 3072 or 4096) || KeyCurveName is not null)
            {
                yield return new ValidationResult("RSA requires a key size of 2048, 3072, or 4096 and no curve.", [nameof(KeySize)]);
            }
        }
        else if (CurveSize is null || KeySize is not null)
        {
            yield return new ValidationResult("EC requires a curve of P-256, P-384, P-521, or P-256K and no key size.", [nameof(KeyCurveName)]);
        }
    }
}
