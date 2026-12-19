using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Navigation;
using Microsoft.Phone.Controls;
using Microsoft.Phone.Shell;
using MetroPinry.Models;
using MetroPinry.Resources;
using MetroPinry.Services;

namespace MetroPinry.Views
{
    public partial class BoardDetailsPage : PhoneApplicationPage
    {
        public static Board SelectedBoard { get; set; }
        private readonly ObservableCollection<Pin> _boardPins = new ObservableCollection<Pin>();
        private readonly HashSet<int> _loadedPinIds = new HashSet<int>();
        private readonly PinryApiService _apiService = new PinryApiService();

        private string _nextPinsUrl;
        private bool _isLoading;
        private bool _isLoadingMore;
        private bool _pendingLoadMore;
        private const int MaxBoardPins = int.MaxValue;

        private int _allBoardOffset;
        private bool _allBoardHasMore;
        private int _loadSessionId;

        public BoardDetailsPage()
        {
            InitializeComponent();
            BoardPinsList.ItemsSource = _boardPins;
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);

            if (SelectedBoard != null)
            {
                LogMemory("enter " + SelectedBoard.Id);
                UpdateBoardHeader();
                ConfigureAppBar();

                if (e.NavigationMode != NavigationMode.Back)
                {
                    PinImageLoader.ResetSession();
                    await LoadPinsAsync();
                }
            }
            else
            {
                if (NavigationService.CanGoBack)
                {
                    NavigationService.GoBack();
                }
            }
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);

            if (e.NavigationMode == NavigationMode.Back)
            {
                _loadSessionId++;
                _isLoading = false;
                _isLoadingMore = false;
                _pendingLoadMore = false;
                _nextPinsUrl = null;
                _allBoardHasMore = false;

                PinImageLoader.ResetSession();

                if (BoardPinsList != null)
                {
                    BoardPinsList.SelectedItem = null;
                }

                _boardPins.Clear();
                _loadedPinIds.Clear();
                LogMemory("back");
            }
        }

        private string NormalizePageUrl(string url)
        {
            if (string.IsNullOrEmpty(url)) return null;

            string baseUrl = StorageService.ServerUrl ?? string.Empty;
            if (baseUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                return "http://" + url.Substring("https://".Length);
            }
            return url;
        }

        private async System.Threading.Tasks.Task LoadPinsAsync()
        {
            if (SelectedBoard == null || _isLoading) return;

            int sessionId = ++_loadSessionId;
            _isLoading = true;
            _pendingLoadMore = false;
            _nextPinsUrl = null;
            _allBoardOffset = 0;
            _allBoardHasMore = false;
            _boardPins.Clear();
            _loadedPinIds.Clear();
            SetProgress(true);

            // 1. Виртуальная доска "all" (все пины пользователя)
            if (SelectedBoard.Id == -1)
            {
                try
                {
                    string username = App.ViewModel.CurrentUser != null
                        ? App.ViewModel.CurrentUser.Username
                        : null;

                    if (string.IsNullOrEmpty(username))
                    {
                        SetProgress(false);
                        _isLoading = false;
                        return;
                    }

                    var resp = await _apiService.GetUserPinsAsync(username, limit: 12, offset: 0);
                    if (sessionId != _loadSessionId) return;

                    Action apply = () =>
                    {
                        if (sessionId != _loadSessionId) return;

                        _boardPins.Clear();
                        _loadedPinIds.Clear();

                        if (resp != null && resp.Results != null)
                        {
                            if (resp.Count > 0)
                            {
                                SelectedBoard.PinsCount = resp.Count;
                            }

                            foreach (var pin in resp.Results)
                            {
                                if (_boardPins.Count >= MaxBoardPins) break;
                                if (_loadedPinIds.Add(pin.Id))
                                {
                                    _boardPins.Add(pin);
                                }
                            }

                            _allBoardOffset = resp.Results.Count;
                            _allBoardHasMore = (_boardPins.Count < MaxBoardPins) &&
                                               (!string.IsNullOrEmpty(resp.Next) || (resp.Count > _allBoardOffset));
                            _nextPinsUrl = NormalizePageUrl(resp.Next);

                            Debug.WriteLine(string.Format("ALL BOARD INIT: loaded={0}, total={1}, hasMore={2}, next={3}",
                                resp.Results.Count, resp.Count, _allBoardHasMore, resp.Next ?? "null"));
                            LogMemory("all loaded " + _boardPins.Count);
                        }

                        if (_boardPins.Count > 0)
                        {
                            ResetBoardScrollToTop();
                        }

                        SetProgress(false);
                        _isLoading = false;

                        if ((_allBoardHasMore && _boardPins.Count <= 12) || _pendingLoadMore)
                        {
                            _pendingLoadMore = false;
                            var ignored = LoadMorePinsAsync();
                        }
                    };

                    if (Dispatcher.CheckAccess())
                        apply();
                    else
                        Dispatcher.BeginInvoke(apply);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine("LOAD ALL USER PINS ERROR: " + ex.Message);
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (sessionId != _loadSessionId) return;
                        SetProgress(false);
                        _isLoading = false;
                    });
                }
                return;
            }

            // 2. Реальная доска Pinry (первая страница)
            try
            {
                var resp = await _apiService.GetBoardPinsAsync(SelectedBoard.Id, SelectedBoard.Name);
                if (sessionId != _loadSessionId) return;

                Action apply = () =>
                {
                    if (sessionId != _loadSessionId) return;

                    _boardPins.Clear();
                    _loadedPinIds.Clear();

                    if (resp != null && resp.Results != null)
                    {
                        _nextPinsUrl = NormalizePageUrl(resp.Next);
                        Debug.WriteLine("BOARD INIT NEXT: " + (_nextPinsUrl ?? "null"));
                        Debug.WriteLine("ADDING PINS TO BOARD VIEW: " + resp.Results.Count);

                        foreach (var pin in resp.Results)
                        {
                            if (_boardPins.Count >= MaxBoardPins) break;
                            if (_loadedPinIds.Add(pin.Id))
                            {
                                _boardPins.Add(pin);
                            }
                        }

                        LogMemory("loaded " + _boardPins.Count);
                    }

                    if (_boardPins.Count > 0)
                    {
                        ResetBoardScrollToTop();
                    }

                    SetProgress(false);
                    _isLoading = false;

                    if ((!string.IsNullOrEmpty(_nextPinsUrl) && _boardPins.Count <= 12) || _pendingLoadMore)
                    {
                        _pendingLoadMore = false;
                        var ignored = LoadMorePinsAsync();
                    }
                };

                if (Dispatcher.CheckAccess())
                    apply();
                else
                    Dispatcher.BeginInvoke(apply);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("LOAD BOARD PINS ERROR: " + ex.Message);
                Dispatcher.BeginInvoke(() =>
                {
                    if (sessionId != _loadSessionId) return;
                    SetProgress(false);
                    _isLoading = false;
                });
            }
        }

        private async System.Threading.Tasks.Task LoadMorePinsAsync()
        {
            if (SelectedBoard == null) return;
            if (_isLoading || _isLoadingMore || _boardPins.Count >= MaxBoardPins) return;

            bool isAllBoard = (SelectedBoard.Id == -1);
            if (isAllBoard && !_allBoardHasMore) return;
            if (!isAllBoard && string.IsNullOrEmpty(_nextPinsUrl)) return;

            int sessionId = _loadSessionId;
            _isLoadingMore = true;
            SetProgress(true);

            try
            {
                PinResponse resp;
                if (isAllBoard)
                {
                    string username = App.ViewModel.CurrentUser != null
                        ? App.ViewModel.CurrentUser.Username
                        : null;

                    if (string.IsNullOrEmpty(username))
                    {
                        return;
                    }

                    Debug.WriteLine(">>> ALL BOARD LOAD MORE OFFSET: " + _allBoardOffset);
                    resp = await _apiService.GetUserPinsAsync(username, limit: 12, offset: _allBoardOffset);
                }
                else
                {
                    Debug.WriteLine(">>> BOARD NEXT PAGE: " + _nextPinsUrl);
                    resp = await _apiService.GetPinsPageAsync(_nextPinsUrl);
                }

                if (sessionId != _loadSessionId) return;

                Action apply = () =>
                {
                    if (sessionId != _loadSessionId) return;

                    if (resp != null && resp.Results != null && resp.Results.Count > 0)
                    {
                        Debug.WriteLine(string.Format("LOAD MORE RESP: count={0}, next={1}",
                            resp.Results.Count, resp.Next ?? "null"));

                        if (isAllBoard)
                        {
                            _allBoardOffset += resp.Results.Count;
                            _allBoardHasMore = (_boardPins.Count < MaxBoardPins) &&
                                               (!string.IsNullOrEmpty(resp.Next) || (resp.Count > _allBoardOffset));
                        }
                        else
                        {
                            _nextPinsUrl = NormalizePageUrl(resp.Next);
                        }

                        int added = 0;
                        foreach (var pin in resp.Results)
                        {
                            if (_boardPins.Count >= MaxBoardPins) break;
                            if (_loadedPinIds.Add(pin.Id))
                            {
                                _boardPins.Add(pin);
                                added++;
                            }
                        }
                        Debug.WriteLine(string.Format("BOARD APPEND: added={0}, total={1}, next={2}",
                            added, _boardPins.Count, _nextPinsUrl ?? "null"));
                        LogMemory("append " + _boardPins.Count);

                        if (added == 0 && !isAllBoard)
                        {
                            _nextPinsUrl = null;
                        }
                    }
                    else
                    {
                        if (isAllBoard)
                            _allBoardHasMore = false;
                        else
                            _nextPinsUrl = null;
                    }
                };

                if (Dispatcher.CheckAccess())
                    apply();
                else
                    Dispatcher.BeginInvoke(apply);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("LOAD MORE BOARD PINS ERROR: " + ex.Message);
            }
            finally
            {
                if (sessionId == _loadSessionId)
                {
                    _isLoadingMore = false;
                    Dispatcher.BeginInvoke(() => SetProgress(false));

                    if (_pendingLoadMore)
                    {
                        _pendingLoadMore = false;
                        var ignored = LoadMorePinsAsync();
                    }
                }
            }
        }

        private async void BoardPinsList_ItemRealized(object sender, ItemRealizationEventArgs e)
        {
            if (SelectedBoard == null) return;

            bool canLoadMore = (SelectedBoard.Id == -1)
                ? _allBoardHasMore
                : !string.IsNullOrEmpty(_nextPinsUrl);

            if (!canLoadMore || _boardPins.Count >= MaxBoardPins)
                return;

            bool isNearEnd = false;
            if (e.ItemKind == LongListSelectorItemKind.ListFooter)
            {
                isNearEnd = true;
            }
            else if (e.ItemKind == LongListSelectorItemKind.Item && e.Container != null)
            {
                var pin = e.Container.Content as Pin;
                if (pin != null && _boardPins.Count > 0)
                {
                    int idx = _boardPins.IndexOf(pin);
                    isNearEnd = idx >= Math.Max(0, _boardPins.Count - 8);
                }
            }

            if (!isNearEnd) return;

            if (_isLoading || _isLoadingMore)
            {
                _pendingLoadMore = true;
                return;
            }

            await LoadMorePinsAsync();
        }

        private void SetProgress(bool isVisible)
        {
            if (BoardProgress != null)
            {
                BoardProgress.IsVisible = isVisible;
            }
        }

        private void UpdateBoardHeader()
        {
            if (SelectedBoard == null) return;

            BoardTitle.Text = SelectedBoard.Name;

            // \uE1F6 — замок, \uE12B — глобус
            BoardVisibilityIcon.Text = SelectedBoard.IsPrivate ? "\uE1F6" : "\uE12B";
        }

        private void ConfigureAppBar()
        {
            if (ApplicationBar == null || SelectedBoard == null) return;

            bool isVirtual = (SelectedBoard.Id == -1);

            if (ApplicationBar.Buttons.Count >= 4)
            {
                var addBtn = ApplicationBar.Buttons[0] as ApplicationBarIconButton;
                var editBtn = ApplicationBar.Buttons[1] as ApplicationBarIconButton;
                var deleteBtn = ApplicationBar.Buttons[2] as ApplicationBarIconButton;
                var refreshBtn = ApplicationBar.Buttons[3] as ApplicationBarIconButton;

                if (addBtn != null)
                {
                    addBtn.Text = AppResources.AddPin;
                }

                if (editBtn != null)
                {
                    editBtn.Text = AppResources.Edit;
                    editBtn.IsEnabled = !isVirtual && SelectedBoard.IsMine;
                }

                if (deleteBtn != null)
                {
                    deleteBtn.Text = AppResources.Delete;
                    deleteBtn.IsEnabled = !isVirtual && SelectedBoard.IsMine;
                }

                if (refreshBtn != null)
                {
                    refreshBtn.Text = AppResources.Refresh;
                }
            }
        }

        private void OnPinSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var selector = sender as LongListSelector;
            if (selector == null || selector.SelectedItem == null) return;

            var pin = selector.SelectedItem as Pin;
            selector.SelectedItem = null;

            PinDetailPage.SourceBoard = SelectedBoard;
            PinDetailPage.SelectedPin = pin;
            NavigationService.Navigate(new Uri("/Views/PinDetailPage.xaml", UriKind.Relative));
        }

        private void OnAddPinToBoardAppBarClick(object sender, EventArgs e)
        {
            if (SelectedBoard == null) return;

            NewPinPage.PinToEdit = null;
            NewPinPage.PreselectedBoard = (SelectedBoard.Id == -1) ? null : SelectedBoard;

            NavigationService.Navigate(new Uri("/Views/NewPinPage.xaml", UriKind.Relative));
        }

        private void OnEditBoardAppBarClick(object sender, EventArgs e)
        {
            if (SelectedBoard == null || SelectedBoard.Id == -1) return;

            NewBoardPage.BoardToEdit = SelectedBoard;
            NavigationService.Navigate(new Uri("/Views/NewBoardPage.xaml", UriKind.Relative));
        }

        private void OnEditPinContextClick(object sender, RoutedEventArgs e)
        {
            var menuItem = sender as MenuItem;
            if (menuItem == null) return;

            var pin = menuItem.DataContext as Pin;
            if (pin == null) return;

            NewPinPage.PinToEdit = pin;
            NavigationService.Navigate(new Uri("/Views/NewPinPage.xaml", UriKind.Relative));
        }

        private async void OnDeletePinContextClick(object sender, RoutedEventArgs e)
        {
            var menuItem = sender as MenuItem;
            if (menuItem == null) return;

            var pin = menuItem.DataContext as Pin;
            if (pin == null) return;

            var result = MessageBox.Show(AppResources.DeletePinConfirm, AppResources.Delete, MessageBoxButton.OKCancel);

            if (result == MessageBoxResult.OK)
            {
                bool success = await _apiService.DeletePinAsync(pin.Id);

                if (success)
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        _boardPins.Remove(pin);
                        _loadedPinIds.Remove(pin.Id);

                        if (App.ViewModel.RecentPins != null && App.ViewModel.RecentPins.Contains(pin))
                        {
                            App.ViewModel.RecentPins.Remove(pin);
                        }
                        if (App.ViewModel.UserPins != null && App.ViewModel.UserPins.Contains(pin))
                        {
                            App.ViewModel.UserPins.Remove(pin);
                        }

                        if (SelectedBoard.PinsCount > 0)
                        {
                            SelectedBoard.PinsCount--;
                        }
                    });
                }
                else
                {
                    MessageBox.Show("Error deleting pin.", AppResources.AppTitle, MessageBoxButton.OK);
                }
            }
        }

        private async void OnRefreshAppBarClick(object sender, EventArgs e)
        {
            PinImageLoader.ResetSession();
            await LoadPinsAsync();
            ResetBoardScrollToTop();
        }

        private async void OnDeleteBoardAppBarClick(object sender, EventArgs e)
        {
            if (SelectedBoard == null || SelectedBoard.Id == -1) return;

            var result = MessageBox.Show(
                string.Format(AppResources.DeleteBoardConfirmFormat, SelectedBoard.Name),
                AppResources.Delete,
                MessageBoxButton.OKCancel);

            if (result != MessageBoxResult.OK) return;

            SetProgress(true);

            bool success = await _apiService.DeleteBoardAsync(SelectedBoard.Id);

            SetProgress(false);

            if (success)
            {
                Dispatcher.BeginInvoke(() =>
                {
                    if (App.ViewModel.Boards != null)
                    {
                        var boardInVm = App.ViewModel.Boards.FirstOrDefault(b => b.Id == SelectedBoard.Id);
                        if (boardInVm != null)
                        {
                            App.ViewModel.Boards.Remove(boardInVm);
                        }
                    }

                    if (App.ViewModel.UserBoardsWithAll != null)
                    {
                        var boardInUserList = App.ViewModel.UserBoardsWithAll.FirstOrDefault(b => b.Id == SelectedBoard.Id);
                        if (boardInUserList != null)
                        {
                            App.ViewModel.UserBoardsWithAll.Remove(boardInUserList);
                        }
                    }

                    SelectedBoard = null;

                    if (NavigationService.CanGoBack)
                    {
                        NavigationService.GoBack();
                    }
                });
            }
            else
            {
                MessageBox.Show("Error deleting board.", AppResources.AppTitle, MessageBoxButton.OK);
            }
        }

        private void LogMemory(string tag)
        {
            long current = Microsoft.Phone.Info.DeviceStatus.ApplicationCurrentMemoryUsage / (1024 * 1024);
            long peak = Microsoft.Phone.Info.DeviceStatus.ApplicationPeakMemoryUsage / (1024 * 1024);
            long limit = Microsoft.Phone.Info.DeviceStatus.ApplicationMemoryUsageLimit / (1024 * 1024);
            Debug.WriteLine(string.Format("MEM [{0}]: {1} MB / peak {2} MB / limit {3} MB", tag, current, peak, limit));
        }

        ~BoardDetailsPage()
        {
            Debug.WriteLine("DISPOSED: BoardDetailsPage");
        }

        private void ResetBoardScrollToTop()
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (BoardPinsList != null && _boardPins.Count > 0)
                {
                    BoardPinsList.SelectedItem = null;
                    var firstItem = _boardPins.FirstOrDefault();
                    if (firstItem != null)
                    {
                        try
                        {
                            BoardPinsList.ScrollTo(firstItem);
                        }
                        catch { }
                    }
                }
            });
        }
    }
}
