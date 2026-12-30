using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;

#nullable disable

namespace Vintagestory.GameContent
{
    public class HandbookTab : GuiTab
    {
        public string CategoryCode;
    }

    public enum EnumHandbookRegexFilterType
    {
        Code,
        Title,
        Text
    }


    public class BrowseHistoryElement
    {
        public GuiHandbookPage Page;
        public Regex FilterRegex;
        public string SearchText;
        public string CategoryCode;
        public float PosY;
    }

    public delegate List<IFlatListItem> OnCreatePagesDelegate<TWorkspace>(TWorkspace workspace);
    public delegate void OnComposePageDelegate(GuiHandbookPage page, GuiComposer detailViewGui, ElementBounds textBounds, ActionConsumable<string> openDetailPageFor);


    public class GuiDialogHandbook<TWorkspace> : GuiDialog
    {
        public override double DrawOrder => 0.2; // Needs to be same as chest container guis so it can be on top of those dialogs if necessary

        protected Dictionary<string, GuiHandbookPage> pageElementByPageCode = [];
        protected internal List<IFlatListItem> allHandbookListItems = [];
        protected List<IFlatListItem> shownHandbookListItems = [];

        protected List<string> categoryCodes = new List<string>();

        protected Stack<BrowseHistoryElement> browseHistory = new Stack<BrowseHistoryElement>();
        protected string currentSearchText;
        protected Regex currentFilterRegex;
        protected GuiComposer overviewGui;
        protected GuiComposer detailViewGui;
        protected bool loadingPagesAsync;
        protected double listHeight = 500;
        protected GuiTab[] tabs;

        public string currentCatgoryCode;
        public override string ToggleKeyCombinationCode => "handbook";

        protected readonly TWorkspace workspace;
        readonly OnCreatePagesDelegate<TWorkspace> createPageHandlerAsync;
        readonly OnComposePageDelegate composePageHandler;

        public virtual string DialogTitle => "";

        public GuiDialogHandbook(ICoreClientAPI capi, TWorkspace workspace, OnCreatePagesDelegate<TWorkspace> createPageHandlerAsync, OnComposePageDelegate composePageHandler) : base(capi)
        {
            this.workspace = workspace;
            this.createPageHandlerAsync = createPageHandlerAsync;
            this.composePageHandler = composePageHandler;

            capi.Settings.AddWatcher<float>("guiScale", (float val) =>
            {
                if (opened)
                {
                    Dispose();
                    initOverviewGui();
                }
            });

            loadEntries();
        }

        protected virtual void loadEntries()
        {
            capi.Logger.VerboseDebug("Starting initialising handbook");
            pageElementByPageCode.Clear();
            shownHandbookListItems.Clear();
            allHandbookListItems.Clear();

            HashSet<string> codes = initCustomPages();
            codes.Add("stack");
            this.categoryCodes = codes.ToList();

            loadingPagesAsync = true;
            TyronThreadPool.QueueTask(LoadPages_Async,"Handbook.LoadPages_Async");

            if (opened)
            {
                initOverviewGui();
                capi.Logger.VerboseDebug("Done creating handbook index GUI");
            }
        }


        public void initOverviewGui()
        {
            ElementBounds searchFieldBounds = ElementBounds.Fixed(GuiStyle.ElementToDialogPadding - 2, 45, 300, 30);
            ElementBounds stackListBounds = ElementBounds.Fixed(0, 0, 500, listHeight).FixedUnder(searchFieldBounds, 5);

            ElementBounds clipBounds = stackListBounds.ForkBoundingParent();
            ElementBounds insetBounds = stackListBounds.FlatCopy().FixedGrow(6).WithFixedOffset(-3, -3);

            ElementBounds scrollbarBounds = insetBounds.CopyOffsetedSibling(3 + stackListBounds.fixedWidth + 7).WithFixedWidth(20);

            ElementBounds closeButtonBounds = ElementBounds
                .FixedSize(0, 0)
                .FixedUnder(clipBounds, 2 * 5 + 8)
                .WithAlignment(EnumDialogArea.RightFixed)
                .WithFixedPadding(20, 4)
                .WithFixedAlignmentOffset(2, 0)
            ;

            ElementBounds bgBounds = ElementBounds.Fill.WithFixedPadding(GuiStyle.ElementToDialogPadding);
            bgBounds.BothSizing = ElementSizing.FitToChildren;
            bgBounds.WithChildren(insetBounds, stackListBounds, scrollbarBounds, closeButtonBounds);

            ElementBounds dialogBounds = ElementStdBounds.AutosizedMainDialog.WithAlignment(EnumDialogArea.None).WithAlignment(EnumDialogArea.CenterFixed).WithFixedPosition(0, 70);
            ElementBounds tabBounds = ElementBounds.Fixed(-200, 35, 200, 545);

            ElementBounds backButtonBounds = ElementBounds
                .FixedSize(0, 0)
                .FixedUnder(clipBounds, 2 * 5 + 5)
                .WithAlignment(EnumDialogArea.LeftFixed)
                .WithFixedPadding(20, 4)
                .WithFixedAlignmentOffset(-6, 3)
            ;

            ElementBounds overviewButtonBounds = ElementBounds
                    .FixedSize(0, 0)
                    .FixedUnder(clipBounds, 2 * 5 + 5)
                    .WithAlignment(EnumDialogArea.CenterFixed)
                    .WithFixedPadding(20, 4)
                    .WithFixedAlignmentOffset(0, 1)
            ;

            if (browseHistory.Count == 0)
            {
                browseHistory.Push(new BrowseHistoryElement
                {
                    SearchText = string.Empty,
                    CategoryCode = null,
                    PosY = 0,
                });
            }

            currentCatgoryCode = browseHistory.Peek().CategoryCode;
            tabs = genTabs(out int curTab);

            overviewGui = capi.Gui
                .CreateCompo("handbook-overview", dialogBounds)
                .AddShadedDialogBG(bgBounds, true)
                .AddDialogTitleBar(DialogTitle, OnTitleBarClose)
                .AddIf(tabs.Length > 0)
                    .AddVerticalTabs(tabs, tabBounds, OnTabClicked, "verticalTabs")
                .EndIf()
                .AddTextInput(searchFieldBounds, FilterItemsBySearchText, CairoFont.WhiteSmallishText(), "searchField")
                .BeginChildElements(bgBounds)
                    .BeginClip(clipBounds)
                        .AddInset(insetBounds, 3)
                        .AddNestedList(stackListBounds, onLeftClickListElement, shownHandbookListItems, "stacklist")
                    .EndClip()
                    .AddVerticalScrollbar(OnNewScrollbarvalueOverviewPage, scrollbarBounds, "scrollbar")
                    .AddIf(capi.IsSinglePlayer && !capi.OpenedToLan)
                        .AddToggleButton(Lang.Get("Pause game"), CairoFont.WhiteDetailText(), onTogglePause, ElementBounds.Fixed(360, -15, 100, 22), "pausegame")
                    .EndIf()
                    .AddSmallButton(Lang.Get("general-back"), OnButtonBack, backButtonBounds, EnumButtonStyle.Normal, "backButton")
                    .AddSmallButton(Lang.Get("handbook-overview"), OnButtonOverview, overviewButtonBounds, EnumButtonStyle.Normal, "overviewButton")
                    .AddSmallButton(Lang.Get("Close Handbook"), OnButtonClose, closeButtonBounds)
                .EndChildElements()
                .Compose()
            ;
            
            float posY = browseHistory.Peek().PosY;

            overviewGui.GetScrollbar("scrollbar").SetHeights(
                (float)listHeight,
                (float)overviewGui.GetNestedList("stacklist").insideBounds.fixedHeight
            );
            
            overviewGui.GetScrollbar("scrollbar").CurrentYPosition = posY;
            OnNewScrollbarvalueOverviewPage(posY);

            var searchInput = overviewGui.GetTextInput("searchField");
            searchInput.SetPlaceHolderText(Lang.Get("Search..."));
            searchInput.SetValue(currentSearchText);

            if (tabs.Length > 0)
            {
                overviewGui.GetVerticalTab("verticalTabs").SetValue(curTab, false);
            }

            var btn = overviewGui.GetToggleButton("pausegame");
            btn?.SetValue(!capi.Settings.Bool["noHandbookPause"]);

            overviewGui.FocusElement(searchInput.TabIndex);
        }

        protected virtual void onTogglePause(bool on)
        {
            capi.PauseGame(on);
            capi.Settings.Bool["noHandbookPause"] = !on;
        }

        protected virtual GuiTab[] genTabs(out int curTab)
        {
            curTab = 0;
            return Array.Empty<GuiTab>();
        }


        protected virtual void OnTabClicked(int index, GuiTab tab)
        {
            SelectTab((tab as HandbookTab).CategoryCode, false);
        }

        public void SelectTab(string code, bool updateGui = true)
        {
            browseHistory.Peek().CategoryCode = currentCatgoryCode = code;
            if (updateGui)
            {
                int index = MemoryExtensions.IndexOf(tabs.Select(tab => (tab as HandbookTab).CategoryCode).ToArray(), code);
                if (index >= 0)
                {
                    overviewGui?.GetVerticalTab("verticalTabs").SetValue(index, false);
                    detailViewGui?.GetVerticalTab("verticalTabs").SetValue(index, false);
                }
            }
            FilterItems();
            capi.Settings.String["currentHandbookCategoryCode"] = currentCatgoryCode;
        }

        public void ReloadPage()
        {
            if (browseHistory.Count > 1)
            {
                initDetailGui();
            } else {
                initOverviewGui();
            }
        }

        protected virtual void initDetailGui()
        {
            ElementBounds textBounds = ElementBounds.Fixed(9, 45, 500, 30 + listHeight + 17);

            ElementBounds clipBounds = textBounds.ForkBoundingParent();
            ElementBounds insetBounds = textBounds.FlatCopy().FixedGrow(6).WithFixedOffset(-3, -3);

            ElementBounds scrollbarBounds = clipBounds.CopyOffsetedSibling(textBounds.fixedWidth + 7, -6, 0, 6).WithFixedWidth(20);

            ElementBounds closeButtonBounds = ElementBounds
                .FixedSize(0, 0)
                .FixedUnder(clipBounds, 2 * 5 + 5)
                .WithAlignment(EnumDialogArea.RightFixed)
                .WithFixedPadding(20, 4)
                .WithFixedAlignmentOffset(-11, 1)
            ;
            ElementBounds backButtonBounds = ElementBounds
                .FixedSize(0, 0)
                .FixedUnder(clipBounds, 2 * 5 + 5)
                .WithAlignment(EnumDialogArea.LeftFixed)
                .WithFixedPadding(20, 4)
                .WithFixedAlignmentOffset(4, 1)
            ;
            ElementBounds overviewButtonBounds = ElementBounds
                .FixedSize(0, 0)
                .FixedUnder(clipBounds, 2 * 5 + 5)
                .WithAlignment(EnumDialogArea.CenterFixed)
                .WithFixedPadding(20, 4)
                .WithFixedAlignmentOffset(0, 1)
            ;

            ElementBounds bgBounds = insetBounds.ForkBoundingParent(5, 40, 36, 52).WithFixedPadding(GuiStyle.ElementToDialogPadding / 2);
            bgBounds.WithChildren(insetBounds, textBounds, scrollbarBounds, backButtonBounds, closeButtonBounds);

            ElementBounds dialogBounds = bgBounds.ForkBoundingParent().WithAlignment(EnumDialogArea.None).WithAlignment(EnumDialogArea.CenterFixed).WithFixedPosition(0, 70);
            ElementBounds tabBounds = ElementBounds.Fixed(-200, 35, 200, 545);

            BrowseHistoryElement curPage = browseHistory.Peek();
            currentCatgoryCode = browseHistory.Peek().CategoryCode;

            capi.World.FrameProfiler.Mark("handbook-opendetailpage-1");
            detailViewGui?.Dispose();
            detailViewGui = capi.Gui
                .CreateCompo("handbook-detail", dialogBounds)
                .AddShadedDialogBG(bgBounds, true)
                .AddDialogTitleBar(DialogTitle, OnTitleBarClose)
                .AddVerticalTabs(genTabs(out int curTab), tabBounds, OnDetailViewTabClicked, "verticalTabs")
                .BeginChildElements(bgBounds)
                    .BeginClip(clipBounds)
                        .AddInset(insetBounds, 3)
            ;
            capi.World.FrameProfiler.Mark("handbook-opendetailpage-2");

            composePageHandler(curPage.Page, detailViewGui, textBounds, OpenDetailPageFor);
            var lastAddedElement = detailViewGui.LastAddedElement;
            capi.World.FrameProfiler.Mark("handbook-opendetailpage-3");

            detailViewGui
                    .EndClip()
                    .AddVerticalScrollbar(OnNewScrollbarvalueDetailPage, scrollbarBounds, "scrollbar")
                    .AddIf(capi.IsSinglePlayer && !capi.OpenedToLan)
                        .AddToggleButton(Lang.Get("Pause game"), CairoFont.WhiteDetailText(), onTogglePause, ElementBounds.Fixed(370, -5, 100, 22), "pausegame")
                    .EndIf()

                    .AddSmallButton(Lang.Get("general-back"), OnButtonBack, backButtonBounds)
                    .AddSmallButton(Lang.Get("handbook-overview"), OnButtonOverview, overviewButtonBounds)
                    .AddSmallButton(Lang.Get("general-close"), OnButtonClose, closeButtonBounds)
                .EndChildElements()
            ;
            detailViewGui.Compose();
            capi.World.FrameProfiler.Mark("handbook-opendetailpage-compose");

            float posY = curPage.PosY;
            if (posY == 0)
            {
                float fullHeight = (float)lastAddedElement.Bounds.fixedHeight;
                if (fullHeight > (float)listHeight)
                {
                    float searchRel = curPage.Page.GetSearchTextPosRel(currentSearchText);
                    posY = Math.Max(0, (searchRel * 0.98f) * fullHeight);
                }
            }
            detailViewGui.GetScrollbar("scrollbar").SetHeights(
                (float)listHeight, (float)lastAddedElement.Bounds.fixedHeight
            );
            detailViewGui.GetScrollbar("scrollbar").CurrentYPosition = posY;
            OnNewScrollbarvalueDetailPage(posY);

            detailViewGui.GetVerticalTab("verticalTabs").SetValue(curTab, false);

            var btn = detailViewGui.GetToggleButton("pausegame");
            btn?.SetValue(!capi.Settings.Bool["noHandbookPause"]);

            capi.World.FrameProfiler.Mark("handbook-opendetailpage-scrollbars");
        }

        protected virtual void OnDetailViewTabClicked(int index, GuiTab tab)
        {
            browseHistory.Clear();
            browseHistory.Push(new BrowseHistoryElement
            {
                SearchText = string.Empty,
                CategoryCode = currentCatgoryCode,
                PosY = 0,
            });
            Search(string.Empty);
            OnTabClicked(index, tab);
            overviewGui.GetScrollbar("scrollbar").CurrentYPosition = 0;
            OnNewScrollbarvalueOverviewPage(0);
        }

        protected bool OnButtonOverview()
        {
            browseHistory.Clear();
            browseHistory.Push(new BrowseHistoryElement
            {
                SearchText = string.Empty,
                CategoryCode = currentCatgoryCode,
                PosY = 0,
            });
            Search(string.Empty);
            currentCatgoryCode = null;
            overviewGui.GetScrollbar("scrollbar").CurrentYPosition = 0;
            OnNewScrollbarvalueOverviewPage(0);
            return true;
        }

        public virtual bool OpenDetailPageFor(string pageCode)
        {
            capi.Gui.PlaySound("menubutton_press");

            if (pageElementByPageCode.TryGetValue(pageCode, out var elem))
            {
                if (browseHistory.Count > 1 && elem == browseHistory.Peek().Page) return true;

                browseHistory.Push(new BrowseHistoryElement()
                {
                    Page = elem,
                    CategoryCode = currentCatgoryCode,
                    PosY = 0
                });
                initDetailGui();

                return true;
            }

            return false;
        }


        protected bool OnButtonBack()
        {
            if (browseHistory.Count <= 1) return true;

            browseHistory.Pop();
            var peek = browseHistory.Peek();
            if (peek.FilterRegex != null)
            {
                overviewGui.GetScrollbar("scrollbar").CurrentYPosition = peek.PosY;
                OnNewScrollbarvalueOverviewPage(peek.PosY);
                RegexFilter(peek.SearchText);
            }
            else if (peek.SearchText != null)
            {
                overviewGui.GetScrollbar("scrollbar").CurrentYPosition = peek.PosY;
                OnNewScrollbarvalueOverviewPage(peek.PosY);
                Search(peek.SearchText);
            }
            else initDetailGui();

            return true;
        }

        protected void onLeftClickListElement(List<IFlatListItem> elements, int index)
        {
            if (elements[index] is INestedListItemWithChildren nestedListItem)
            {
                nestedListItem.IsExpanded = !nestedListItem.IsExpanded;
                var stacklist = overviewGui.GetNestedList("stacklist");
                stacklist.CalcTotalHeight();
                overviewGui.GetScrollbar("scrollbar").SetHeights(
                    (float)listHeight, (float)stacklist.insideBounds.fixedHeight
                );

                return;
            }

            browseHistory.Push(new BrowseHistoryElement()
            {
                Page = elements[index] as GuiHandbookPage,
                CategoryCode = currentCatgoryCode
            });

            initDetailGui();
        }


        protected void OnNewScrollbarvalueOverviewPage(float value)
        {
            GuiElementNestedList stacklist = overviewGui.GetNestedList("stacklist");

            stacklist.insideBounds.fixedY = 3 - value;
            stacklist.insideBounds.CalcWorldBounds();

            var peek = browseHistory.Peek();
            if (peek.SearchText == null && peek.FilterRegex == null) return;
            browseHistory.Peek().PosY = value;
        }

        protected void OnNewScrollbarvalueDetailPage(float value)
        {
            GuiElementRichtext richtextElem = detailViewGui.GetRichtext("richtext");
            richtextElem.Bounds.fixedY = 3 - value;
            richtextElem.Bounds.CalcWorldBounds();

            var peek = browseHistory.Peek();
            if (peek.SearchText != null || peek.FilterRegex != null) return;
            peek.PosY = value;
        }

        protected void OnTitleBarClose()
        {
            TryClose();
        }

        protected bool OnButtonClose()
        {
            TryClose();
            return true;
        }

        public override void OnGuiOpened()
        {
            initOverviewGui();
            base.OnGuiOpened();

            if (capi.IsSinglePlayer && !capi.OpenedToLan && !capi.Settings.Bool["noHandbookPause"]) capi.PauseGame(true);
        }

        public override void OnGuiClosed()
        {
            overviewGui.GetTextInput("searchField").SetValue("");
            browseHistory.Clear();

            if (capi.IsSinglePlayer && !capi.OpenedToLan && !capi.Settings.Bool["noHandbookPause"])
            {
                // Player might be still in the Create Character Dialog where he clicked one of the links there
                if (capi.OpenedGuis.FirstOrDefault(dlg => dlg is GuiDialogCreateCharacter) == null)
                {
                    capi.PauseGame(false);
                }
            }

            base.OnGuiClosed();
        }




        protected virtual HashSet<string> initCustomPages()
        {
            return new HashSet<string>();
        }

        protected virtual void LoadPages_Async()
        {
            allHandbookListItems.AddRange(createPageHandlerAsync(workspace));
            loadPageElementsByPageCodes(allHandbookListItems);

            loadingPagesAsync = false;

            if (opened && overviewGui != null)
            {
                capi.Event.EnqueueMainThreadTask(FilterItems, "Handbook.FilterItems");
            }
        }

        private void loadPageElementsByPageCodes(List<IFlatListItem> list)
        {
            foreach (var listItem in list)
            {
                switch (listItem)
                {
                    case GuiHandbookNestedListItem nestedItem:
                        loadPageElementsByPageCodes(nestedItem.Children);
                        break;
                    case GuiHandbookPage page:
                        pageElementByPageCode[page.PageCode] = page;
                        break;
                }
            }
        }

        public void Search(string text)
        {
            currentFilterRegex = null;
            SingleComposer = overviewGui;
            overviewGui.GetTextInput("searchField").SetValue(text);
            SelectTab(browseHistory.Peek().CategoryCode);

            if (browseHistory.Peek().SearchText == text) return;

            capi.Gui.PlaySound("menubutton_press");

            browseHistory.Push(new BrowseHistoryElement()
            {
                Page = null,
                SearchText = text,
                CategoryCode = null,
                PosY = 0
            });

            SelectTab(null);

            overviewGui.GetScrollbar("scrollbar").CurrentYPosition = 0;
            OnNewScrollbarvalueOverviewPage(0);
        }

        public void RegexFilter(string pattern)
        {
            if (loadingPagesAsync || string.IsNullOrEmpty(pattern) || pattern.Length == 0) return;

            var filterType = pattern[0] switch
            {
                't' => EnumHandbookRegexFilterType.Title,
                'd' => EnumHandbookRegexFilterType.Text,
                _ => EnumHandbookRegexFilterType.Code
            };

            string cleanPattern = filterType != EnumHandbookRegexFilterType.Code ? pattern?[1..] : pattern;

            if (browseHistory.Peek().FilterRegex?.ToString() == cleanPattern) currentFilterRegex = browseHistory.Peek().FilterRegex;
            else currentFilterRegex = new Regex(cleanPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled | RegexOptions.Multiline);

            currentSearchText = pattern;
            overviewGui.GetTextInput("searchField").SetValue(pattern);

            shownHandbookListItems.Clear();
            filterItemsRegex(allHandbookListItems, shownHandbookListItems, currentFilterRegex, filterType);

            GuiElementNestedList stacklist = overviewGui.GetNestedList("stacklist");
            stacklist.CalcTotalHeight();
            overviewGui.GetScrollbar("scrollbar").SetHeights(
                (float)listHeight, (float)stacklist.insideBounds.fixedHeight
            );

            if (browseHistory.Peek().SearchText == pattern) return;

            capi.Gui.PlaySound("menubutton_press");

            if (browseHistory.Peek().FilterRegex != null)
            {
                browseHistory.Peek().FilterRegex = currentFilterRegex;
                return;
            }

            browseHistory.Push(new BrowseHistoryElement()
            {
                Page = null,
                FilterRegex = currentFilterRegex,
                SearchText = pattern,
                PosY = 0
            });

            overviewGui.GetScrollbar("scrollbar").CurrentYPosition = 0;
            OnNewScrollbarvalueOverviewPage(0);
        }


        protected void FilterItemsBySearchText(string text)
        {
            if (currentSearchText == text) return;
            if (browseHistory.Peek().SearchText != null)
            {
                browseHistory.Peek().SearchText = text;
                if (text is ['^', .. _, '$'] or [_, '^', .. _, '$'])
                {
                    if (text[0] is 't' or 'd' or '^')
                    {
                        RegexFilter(text);
                        return;
                    }
                }
            }

            currentFilterRegex = null;
            currentSearchText = text;
            FilterItems();
        }

        public void FilterItems()
        {
            shownHandbookListItems.Clear();

            if (!loadingPagesAsync)
            {
                string searchText = currentSearchText ?? string.Empty;
                var regex = RegexFromSearchText(searchText);
                var strictRegex = RegexFromSearchText(searchText, true);

                filterItemsRecursive(allHandbookListItems, shownHandbookListItems, searchText, regex, strictRegex, out _);
            }

            GuiElementNestedList stacklist = overviewGui.GetNestedList("stacklist");
            stacklist.CalcTotalHeight();
            overviewGui.GetScrollbar("scrollbar").SetHeights(
                (float)listHeight, (float)stacklist.insideBounds.fixedHeight
            );
        }

        private void filterItemsRecursive(List<IFlatListItem> elements, List<IFlatListItem> filteredElements, string searchText, Regex regex, Regex strictRegex, out List<WeightedHandbookListItem> weightedListItems)
        {
            weightedListItems = new List<WeightedHandbookListItem>();
            bool filtered = !string.IsNullOrWhiteSpace(currentSearchText);
            foreach (var element in elements)
            {
                if (element is INestedListItemWithChildren nestedListItem)
                {
                    nestedListItem.IsFiltered = filtered;
                    nestedListItem.FilteredChildren.Clear();
                    filterItemsRecursive(nestedListItem.Children, nestedListItem.FilteredChildren, searchText, regex, strictRegex, out var nestedWeightedListItems);
                    nestedListItem.AddWeightedHandbookListItem(regex, strictRegex, ref weightedListItems, nestedWeightedListItems);
                    continue;
                }

                if (element is not GuiHandbookPage page) continue;

                if (currentCatgoryCode != null)
                {
                    if (currentCatgoryCode == "craftable")
                    {
                        if (!page.IsCraftable && page.CategoryCode != "craftable") continue;
                    }
                    else if (page.CategoryCode != currentCatgoryCode) continue;
                }
                if (page.IsDuplicate) continue;

                var pageText = page.GetPageText();
                var titleMatches = CountMatches(pageText.Title, regex);
                var strictTitleMatches = CountMatches(pageText.Title, strictRegex);
                if (strictTitleMatches > 0 && !string.IsNullOrWhiteSpace(pageText.Title) &&
                    pageText.Title.StartsWith(searchText, StringComparison.OrdinalIgnoreCase))
                {
                    strictTitleMatches++;
                    titleMatches += searchText.Length * 50 / pageText.Title.Length;
                }
                var textMatches = CountMatches(pageText.Text, regex);
                if (titleMatches > 0 || textMatches > 0)
                    weightedListItems.Add(new WeightedHandbookListItem
                    {
                        ListItem = page,
                        TitleMatches = titleMatches,
                        StrictTitleMatches = strictTitleMatches,
                        TitleLength = pageText.Title?.Length ?? 0,
                        TextMatches = textMatches,
                        SearchWeight = 1 + page.SearchWeightOffset
                    });
            };
            if (searchText.Length > 0)
            {
                weightedListItems.Sort((a, b) =>
                {
                    // Start by comparing strict word matches in the title
                    var strictSort = b.StrictTitleMatches - a.StrictTitleMatches;
                    if (strictSort != 0) return strictSort;
                    // Then for fuzzier matches in the title
                    var titleSort = b.TitleMatches - a.TitleMatches;
                    if (titleSort != 0) return titleSort;
                    // Then we use the search weight to sort matches
                    var weightSort = b.SearchWeight.CompareTo(a.SearchWeight);
                    if (weightSort != 0) return weightSort;
                    // Then for length of the title
                    var lengthSort = a.TitleLength - b.TitleLength;
                    if (lengthSort != 0) return lengthSort;

                    // Then we will compare number of matches in the text and finally the search weight offset for just a bit extra
                    return b.TextMatches - a.TextMatches;
                });
            }

            foreach (var listItem in weightedListItems) filteredElements.Add(listItem.ListItem);
        }

        private void filterItemsRegex(List<IFlatListItem> elements, List<IFlatListItem> filteredElements, Regex regex, EnumHandbookRegexFilterType filterType)
        {
            foreach (var element in elements)
            {
                if (element is INestedListItemWithChildren nestedListItem)
                {
                    filterItemsRegex(nestedListItem.Children, filteredElements, regex, filterType);
                    continue;
                }

                if (element is not GuiHandbookPage page) continue;

                if (page.IsDuplicate) continue;

                string filterString = filterType switch
                {
                    EnumHandbookRegexFilterType.Title => page.GetPageText().Title,
                    EnumHandbookRegexFilterType.Text => page.GetPageText().Text,
                    _ => page.PageCode
                };

                if (!string.IsNullOrEmpty(filterString) && regex.IsMatch(filterString)) filteredElements.Add(page);
            }
        }

        public override void OnRenderGUI(float deltaTime)
        {
            if (browseHistory.Count == 0 || browseHistory.Peek().SearchText != null || browseHistory.Peek().FilterRegex != null)
            {
                SingleComposer = overviewGui;
            }
            else
            {
                SingleComposer = detailViewGui;
            }

            if (SingleComposer == overviewGui)
            {
                overviewGui.GetButton("backButton").Enabled = browseHistory.Count > 1;
                overviewGui.GetButton("overviewButton").Enabled = browseHistory.Count > 1;
            }

            base.OnRenderGUI(deltaTime);
        }

        public override void OnMouseUp(MouseEvent args)
        {
            base.OnMouseUp(args);
            var currentPos = capi.Gui.GetDialogPosition(SingleComposer.DialogName);

            if (capi.Gui.GetDialogPosition(overviewGui.DialogName) != currentPos)
            {
                capi.Gui.SetDialogPosition(overviewGui!.DialogName, currentPos);
                overviewGui.Dispose();
                initOverviewGui();
            }

            string detailDialogName = detailViewGui?.DialogName ?? "handbook-detail";
            if (capi.Gui.GetDialogPosition(detailDialogName) != currentPos)
            {
                capi.Gui.SetDialogPosition(detailDialogName, currentPos);
            }
        }

        public override bool PrefersUngrabbedMouse => true;

        public override bool CaptureAllInputs()
        {
            return false;
        }

        public override void Dispose()
        {
            if (allHandbookListItems != null)
            {
                foreach (IFlatListItem elem in allHandbookListItems)
                {
                    elem?.Dispose();
                }
            }

            overviewGui?.Dispose();
            detailViewGui?.Dispose();
        }
    }
}
