using MudBlazor;
using StockFlow.Application.MasterData;
using StockFlow.Domain.Common;
using StockFlow.Web.Components.Shared;

namespace StockFlow.Web.Components.Pages.MasterData.Common;

/// <summary>
/// Deactivate / Activate with the guards (M3-07): deactivation first asks the server what blocks it and shows the
/// list (nothing to confirm); otherwise a ConfirmDialog runs the action. A block that appears between the check and
/// the action is shown the same way.
/// </summary>
public static class ActivationFlow
{
    /// <summary>Returns true when the record's status changed.</summary>
    public static async Task<bool> ToggleAsync(IDialogService dialogs, bool isActive, string name,
        Func<Task<DeactivationCheckDto>> check, Func<Task> deactivate, Func<Task> activate)
    {
        if (!isActive)
        {
            var activated = await ConfirmDialog.ShowAsync(dialogs, new ConfirmOptions($"Activate {name}",
                $"{name} can be chosen on new documents again.", ConfirmText: "Activate", OnConfirm: _ => activate()));
            return activated is not null;
        }

        var result = await check();
        if (!result.CanDeactivate)
        {
            await ShowBlockedAsync(dialogs, name, result.Blockers);
            return false;
        }
        DeactivationBlockedDetails? blocked = null;
        var confirmed = await ConfirmDialog.ShowAsync(dialogs, new ConfirmOptions($"Deactivate {name}",
            $"{name} can no longer be chosen on new documents. Existing documents and history are kept.",
            ConfirmText: "Deactivate", Destructive: true,
            OnConfirm: async _ =>
            {
                try
                {
                    await deactivate();
                }
                catch (DomainException ex) when (ex.Details is DeactivationBlockedDetails details)
                {
                    blocked = details; // shown below with the full list
                }
            }));
        if (blocked is not null)
        {
            await ShowBlockedAsync(dialogs, name, blocked.Blockers);
            return false;
        }
        return confirmed is not null;
    }

    public static async Task ShowBlockedAsync(IDialogService dialogs, string name, IReadOnlyList<DeactivationBlocker> blockers)
    {
        var parameters = new DialogParameters<BlockedDialog>
        {
            { d => d.Name, name },
            { d => d.Blockers, blockers },
        };
        var reference = await dialogs.ShowAsync<BlockedDialog>("Can't deactivate", parameters,
            new DialogOptions { MaxWidth = MaxWidth.Small, FullWidth = true, CloseOnEscapeKey = true });
        await reference.Result;
    }
}
