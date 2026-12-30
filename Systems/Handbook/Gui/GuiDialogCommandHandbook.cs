using System.Collections.Generic;
using Vintagestory.API.Client;
using Vintagestory.API.Config;

#nullable disable

namespace Vintagestory.GameContent
{

    public class GuiDialogCommandHandbook : GuiDialogHandbook<ServerCommandsSyntax>
    {
        public override string DialogTitle => Lang.Get("Command Handbook");

        public GuiDialogCommandHandbook(ICoreClientAPI capi, ServerCommandsSyntax commands, OnCreatePagesDelegate<ServerCommandsSyntax> createPageHandlerAsync, OnComposePageDelegate composePageHandler)
            : base(capi, commands, createPageHandlerAsync, composePageHandler)
        {
            categoryCodes = new List<string>() { null, "server", "client" };
        }

        protected override GuiTab[] genTabs(out int curTab)
        {
            curTab = 0;
            return new GuiTab[]
            {
                new HandbookTab() { Name=Lang.Get("All"), CategoryCode = null },
                new HandbookTab() { Name=Lang.Get("Server Commands"), CategoryCode = "server" },
                new HandbookTab() { Name=Lang.Get("Client Commands"), CategoryCode = "client" },
            };
        }
    }
}
