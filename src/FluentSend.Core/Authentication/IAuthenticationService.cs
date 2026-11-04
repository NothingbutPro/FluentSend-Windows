namespace FluentSend.Core.Authentication;

public sealed record PairingAvailability(bool CanPair, string Reason);

// Intentionally no token, credential or device identity contract: that contract is not available yet.
public interface IAuthenticationService
{
    PairingAvailability GetPairingAvailability();
}

public sealed class UnavailableAuthenticationService : IAuthenticationService
{
    public PairingAvailability GetPairingAvailability() => new(false,
        "Account pairing is unavailable until the secure pairing contract is defined. No QR code or credentials are generated.");
}
