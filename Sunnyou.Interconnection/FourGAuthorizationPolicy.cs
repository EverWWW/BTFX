
namespace Sunnyou.Interconnection;

internal static class FourGAuthorizationPolicy
{
    public static void ResetForApplicationStart(FourGOptions settings)
    {
        if (!settings.AuthorizationControlEnabled)
        {
            return;
        }

        settings.IsLocked = true;
        settings.RemainingAuthorizationCount = 0;
        settings.IsUnlimitedAuthorization = false;
    }

    public static void ApplyAuthorization(FourGOptions settings, ushort count)
    {
        settings.AuthorizationControlEnabled = true;
        settings.IsLocked = false;
        settings.RemainingAuthorizationCount = count;
        settings.IsUnlimitedAuthorization = count == 0;
    }

    public static void CompleteSuccessfulAssessment(FourGOptions settings)
    {
        if (!settings.AuthorizationControlEnabled || settings.IsLocked || settings.IsUnlimitedAuthorization)
        {
            return;
        }

        if (settings.RemainingAuthorizationCount > 0)
        {
            settings.RemainingAuthorizationCount--;
        }

        if (settings.RemainingAuthorizationCount == 0)
        {
            settings.IsLocked = true;
        }
    }

    public static void Lock(FourGOptions settings)
    {
        settings.AuthorizationControlEnabled = true;
        settings.IsLocked = true;
        settings.RemainingAuthorizationCount = 0;
        settings.IsUnlimitedAuthorization = false;
    }

    public static void Disable(FourGOptions settings)
    {
        settings.AuthorizationControlEnabled = false;
        settings.IsLocked = false;
        settings.RemainingAuthorizationCount = 0;
        settings.IsUnlimitedAuthorization = false;
    }
}
