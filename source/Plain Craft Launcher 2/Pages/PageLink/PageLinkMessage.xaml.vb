Imports System.Windows
Imports System.Windows.Controls
Imports System.Windows.Input
Imports System.Windows.Media
Imports System.Windows.Threading

''' <summary>
''' 「联机 → 消息」：系统消息、好友会话列表与聊天卡片。
''' </summary>
Public Class PageLinkMessage
    Implements IRefreshable

    Private Built As Boolean = False
    Private Refreshing As Boolean = False
    Private LoadingChat As Boolean = False
    Private PendingChatReload As Boolean = False
    Private ReadOnly ChatLock As New Object()
    Private Sending As Boolean = False
    Private ListTick As Integer = 0
    Private PollTimer As DispatcherTimer
    Private HubHooked As Boolean = False

    '当前打开的聊天
    Private CurrentPeer As String = ""
    Private CurrentPeerName As String = ""
    Private LastMessageId As Long = 0

    '从好友页点「发消息」时先记下目标，进入本页后自动打开聊天
    Public Shared PendingPeerId As String = ""
    Public Shared PendingPeerName As String = ""

    Private Sub PageEnterHandler() Handles Me.PageEnter
        If Not Built Then
            Built = True
            BuildTools()
        End If
        '订阅中控长连接事件：在线时消息/会话变更实时到达，断线回退轮询
        If Not HubHooked Then
            HubHooked = True
            AddHandler ModHub.SocialEvent, AddressOf OnHubEvent
            AddHandler ModHub.Connected, AddressOf OnHubConnected
        End If
        If Not String.IsNullOrWhiteSpace(PendingPeerId) Then
            Dim Peer As String = PendingPeerId
            Dim PeerName As String = PendingPeerName
            PendingPeerId = ""
            PendingPeerName = ""
            OpenChat(Peer, PeerName)
        Else
            CloseChat()
            RefreshAll()
        End If
        If PollTimer Is Nothing Then
            PollTimer = New DispatcherTimer With {.Interval = TimeSpan.FromSeconds(5)}
            AddHandler PollTimer.Tick, Sub() Poll()
        End If
        PollTimer.Stop()
        PollTimer.Start()
    End Sub

    Private Sub PageExitHandler() Handles Me.PageExit
        If PollTimer IsNot Nothing Then PollTimer.Stop()
        If HubHooked Then
            HubHooked = False
            RemoveHandler ModHub.SocialEvent, AddressOf OnHubEvent
            RemoveHandler ModHub.Connected, AddressOf OnHubConnected
        End If
    End Sub

    ''' <summary>中控长连接事件（后台线程）：按事件刷新当前聊天或列表。</summary>
    Private Sub OnHubEvent(EventName As String, Payload As JObject)
        Select Case EventName
            Case "message"
                Dim Peer As String = If(Payload IsNot Nothing, If(Payload("peer")?.ToString(), ""), "")
                RunInUi(
                Sub()
                    If PanChat.Visibility = Visibility.Visible AndAlso CurrentPeer <> "" Then
                        '当前聊天：拉取新消息（按 LastMessageId 增量）；来自别的会话则只更新徽章
                        If Peer = "" OrElse String.Equals(Peer, CurrentPeer, StringComparison.OrdinalIgnoreCase) Then
                            LoadChat(LastMessageId, False)
                        End If
                    Else
                        RefreshAll(Silent:=True)
                    End If
                End Sub)
            Case "conversation"
                RunInUi(
                Sub()
                    If PanChat.Visibility <> Visibility.Visible Then RefreshAll(Silent:=True)
                End Sub)
            Case "refresh"
                Dim Scope As String = If(Payload IsNot Nothing, If(Payload("scope")?.ToString(), ""), "")
                If Scope = "messages" OrElse Scope = "all" Then
                    RunInUi(
                    Sub()
                        If PanChat.Visibility = Visibility.Visible AndAlso CurrentPeer <> "" Then
                            LoadChat(LastMessageId, False)
                        Else
                            RefreshAll(Silent:=True)
                        End If
                    End Sub)
                End If
        End Select
    End Sub

    ''' <summary>长连接建立/重连成功：补拉一次当前页面数据。</summary>
    Private Sub OnHubConnected()
        RunInUi(
        Sub()
            If PanChat.Visibility = Visibility.Visible AndAlso CurrentPeer <> "" Then
                LoadChat(LastMessageId, False)
            Else
                RefreshAll(Silent:=True)
            End If
        End Sub)
    End Sub

    Public Sub Refresh() Implements IRefreshable.Refresh
        If PanChat.Visibility = Visibility.Visible AndAlso CurrentPeer <> "" Then
            LoadChat(LastMessageId, False)
        Else
            RefreshAll()
        End If
    End Sub

    ''' <summary>停留在列表时每 20 秒刷新一次，聊天中每 5 秒拉取新消息；中控长连接在线时由事件驱动，不轮询。</summary>
    Private Sub Poll()
        If ModHub.IsConnected Then Return
        If PanChat.Visibility = Visibility.Visible Then
            If CurrentPeer <> "" Then LoadChat(LastMessageId, False)
            Return
        End If
        ListTick += 1
        If ListTick >= 4 Then
            ListTick = 0
            RefreshAll(Silent:=True)
        End If
    End Sub

    Private Sub BuildTools()
        PanTools.Children.Clear()
        Dim BtnRefresh As New MyButton With {.Text = "刷新", .Height = 30, .MinWidth = 76}
        AddHandler BtnRefresh.Click, Sub() RefreshAll()
        PanTools.Children.Add(BtnRefresh)
    End Sub

#Region "列表"

    Private Sub RefreshAll(Optional Silent As Boolean = False)
        If Refreshing Then Return
        Refreshing = True
        If Not Silent Then LabStatus.Text = "正在连接服务器……"
        RunInNewThread(
        Sub()
            Try
                ModSocial.EnsureLogin()
                Dim Conversations As JArray = ModSocial.MessageConversations()
                Dim SystemData As JObject = ModSocial.ClubSystemMessages()
                '活动包失败不能拖垮整页消息，单独兜底
                Dim PackageData As JObject = Nothing
                Try
                    PackageData = ModSocial.ActivityPackages()
                Catch ex As Exception
                    Logger.Warn(ex, "加载活动包失败")
                End Try
                Dim PackageUnread As Integer = 0
                If PackageData IsNot Nothing AndAlso PackageData("unread") IsNot Nothing Then
                    PackageUnread = PackageData("unread").ToObject(Of Integer)()
                End If
                RunInUi(
                Sub()
                    RenderSystem(SystemData)
                    RenderActivityPackages(PackageData)
                    RenderConversations(Conversations)
                    LabStatus.Text = "已连接社团服务器"
                    ApplyUnreadTotal(Conversations, PackageUnread)
                End Sub)
            Catch ex As Exception
                Logger.Warn(ex, "加载消息失败")
                RunInUi(
                Sub()
                    If Not Silent Then LabStatus.Text = ModSocial.FriendlyError(ex)
                End Sub)
            Finally
                Refreshing = False
            End Try
        End Sub, "SocialMessages")
    End Sub

    ''' <summary>
    ''' 用刚拉到的会话算未读总数；系统消息在渲染时已标记已读，活动包展示即视为已读，
    ''' 因此只把好友未读与「本次进入前仍未读」的活动包计入。
    ''' </summary>
    Private Sub ApplyUnreadTotal(Conversations As JArray, Optional PackageUnread As Integer = 0)
        Dim Total As Integer = Math.Max(0, PackageUnread)
        If Conversations IsNot Nothing Then
            For Each Token As JToken In Conversations
                Dim Item As JObject = TryCast(Token, JObject)
                If Item IsNot Nothing AndAlso Item("unread") IsNot Nothing Then
                    Total += Item("unread").ToObject(Of Integer)()
                End If
            Next
        End If
        If FrmMain IsNot Nothing Then FrmMain.ApplyUnreadBadge(Total)
    End Sub

    Private Sub RenderConversations(Items As JArray)
        PanConversations.Children.Clear()
        If Items Is Nothing OrElse Items.Count = 0 Then
            PanConversations.Children.Add(SocialSectionTitle("好友消息"))
            PanConversations.Children.Add(SocialLabel("还没有和好友聊过天。到「好友」页面点击「发消息」就能开始。"))
            Return
        End If
        PanConversations.Children.Add(SocialSectionTitle($"好友消息（{Items.Count}）"))
        For Each Item As JToken In Items
            Dim Row As FrameworkElement = BuildConversationRow(TryCast(Item, JObject))
            If Row IsNot Nothing Then PanConversations.Children.Add(Row)
        Next
    End Sub

    Private Function BuildConversationRow(Item As JObject) As FrameworkElement
        If Item Is Nothing Then Return Nothing
        Dim PeerId As String = If(Item("accountId")?.ToString(), "")
        If String.IsNullOrWhiteSpace(PeerId) Then Return Nothing
        Dim Name As String = If(Item("name")?.ToString(), "好友")
        Dim Content As String = If(Item("content")?.ToString(), "")
        Dim Mine As Boolean = Item("mine") IsNot Nothing AndAlso Item("mine").ToObject(Of Boolean)()
        Dim Unread As Integer = 0
        If Item("unread") IsNot Nothing Then Unread = Item("unread").ToObject(Of Integer)()
        Dim Avatar As String = Item("avatarUrl")?.ToString()

        Dim Row As New Grid With {.Height = 46, .Background = Brushes.Transparent, .Cursor = Cursors.Hand}
        Row.ColumnDefinitions.Add(New ColumnDefinition With {.Width = New GridLength(1, GridUnitType.Star)})
        Row.ColumnDefinitions.Add(New ColumnDefinition With {.Width = GridLength.Auto})

        Dim Person As New StackPanel With {
            .Orientation = Orientation.Horizontal, .VerticalAlignment = VerticalAlignment.Center}
        Person.Children.Add(SocialAvatar(Avatar, 32, Name))
        Dim Info As New StackPanel With {.Margin = New Thickness(9, 0, 0, 0), .VerticalAlignment = VerticalAlignment.Center}
        Info.Children.Add(New TextBlock With {
            .Text = Name, .FontSize = 12.5, .Foreground = SocialBrush(Color.FromRgb(&H33, &H33, &H33)),
            .TextTrimming = TextTrimming.CharacterEllipsis})
        Info.Children.Add(New TextBlock With {
            .Text = If(Mine, "我：" & Content, Content), .FontSize = 11, .Opacity = 0.55,
            .Margin = New Thickness(0, 2, 0, 0), .MaxWidth = 380,
            .TextTrimming = TextTrimming.CharacterEllipsis})
        Person.Children.Add(Info)
        Grid.SetColumn(Person, 0)
        Row.Children.Add(Person)

        If Unread > 0 Then
            Dim Badge As New Border With {
                .CornerRadius = New CornerRadius(9), .MinWidth = 18, .Height = 18,
                .Padding = New Thickness(5, 0, 5, 0),
                .Background = SocialBrush(SocialRed), .VerticalAlignment = VerticalAlignment.Center,
                .Child = New TextBlock With {
                    .Text = If(Unread > 99, "99+", Unread.ToString()), .FontSize = 10.5,
                    .Foreground = Brushes.White, .HorizontalAlignment = HorizontalAlignment.Center,
                    .VerticalAlignment = VerticalAlignment.Center}}
            Grid.SetColumn(Badge, 1)
            Row.Children.Add(Badge)
        End If

        AddHandler Row.MouseLeftButtonUp, Sub() OpenChat(PeerId, Name)
        Return Row
    End Function

    Private Sub RenderSystem(Data As JObject)
        PanSystem.Children.Clear()
        If Data Is Nothing Then Return
        Dim Items As JArray = TryCast(Data("items"), JArray)
        If Items Is Nothing OrElse Items.Count = 0 Then Return
        PanSystem.Children.Add(SocialSectionTitle("系统消息"))
        Dim MaxId As Long = 0
        For Each Token As JToken In Items
            Dim Item As JObject = TryCast(Token, JObject)
            If Item Is Nothing Then Continue For
            Dim Id As Long
            If Long.TryParse(Item("id")?.ToString(), Id) AndAlso Id > MaxId Then MaxId = Id
            PanSystem.Children.Add(BuildSystemCard(Item))
        Next
        Dim Unread As Integer = 0
        If Data("unread") IsNot Nothing Then Unread = Data("unread").ToObject(Of Integer)()
        If Unread > 0 AndAlso MaxId > 0 Then
            RunInNewThread(
            Sub()
                Try
                    ModSocial.MarkSystemMessagesRead(MaxId)
                Catch ex As Exception
                    Logger.Warn(ex, "标记系统消息已读失败")
                End Try
            End Sub, "SocialSystemRead")
        End If
    End Sub

    Private Function BuildSystemCard(Item As JObject) As FrameworkElement
        Dim Unread As Boolean = Item("unread") IsNot Nothing AndAlso Item("unread").ToObject(Of Boolean)()
        Dim Card As New Border With {
            .CornerRadius = New CornerRadius(8), .Padding = New Thickness(14, 10, 14, 10),
            .Margin = New Thickness(0, 6, 0, 0),
            .BorderThickness = New Thickness(1),
            .BorderBrush = SocialBrush(Color.FromArgb(20, 0, 0, 0)),
            .Background = SocialBrush(Color.FromArgb(10, 0, 0, 0))}
        Dim Stack As New StackPanel
        Dim Head As New StackPanel With {.Orientation = Orientation.Horizontal, .VerticalAlignment = VerticalAlignment.Center}
        Head.Children.Add(New TextBlock With {
            .Text = If(String.IsNullOrWhiteSpace(Item("title")?.ToString()), "系统通知", Item("title").ToString()),
            .FontSize = 12.5, .FontWeight = FontWeights.SemiBold, .TextWrapping = TextWrapping.Wrap, .MaxWidth = 400,
            .Foreground = SocialBrush(Color.FromRgb(&H33, &H33, &H33))})
        If Unread Then Head.Children.Add(SocialBadge("新", SocialBlue))
        Head.Children.Add(New TextBlock With {
            .Text = FormatChatTime(Item("at")?.ToString()), .FontSize = 10.5, .Opacity = 0.5,
            .Margin = New Thickness(8, 0, 0, 0), .VerticalAlignment = VerticalAlignment.Center})
        Stack.Children.Add(Head)
        Stack.Children.Add(New TextBlock With {
            .Text = If(Item("content")?.ToString(), ""), .FontSize = 12, .TextWrapping = TextWrapping.Wrap,
            .Opacity = 0.85, .Margin = New Thickness(0, 6, 0, 0)})
        Card.Child = Stack
        Return Card
    End Function

    ''' <summary>
    ''' 活动包：管理员定向推送给该活动报名者的整合包，服务端只保留 3 天。
    ''' </summary>
    Private Sub RenderActivityPackages(Data As JObject)
        If Data Is Nothing Then Return
        Dim Items As JArray = TryCast(Data("items"), JArray)
        If Items Is Nothing OrElse Items.Count = 0 Then Return
        PanSystem.Children.Add(SocialSectionTitle($"活动包（{Items.Count}）"))
        Dim UnreadIds As New List(Of String)
        For Each Token As JToken In Items
            Dim Item As JObject = TryCast(Token, JObject)
            If Item Is Nothing Then Continue For
            PanSystem.Children.Add(BuildPackageCard(Item))
            Dim ReadFlag As Boolean = Item("read") IsNot Nothing AndAlso Item("read").ToObject(Of Boolean)()
            If Not ReadFlag Then UnreadIds.Add(If(Item("id")?.ToString(), ""))
        Next
        '展示即视为已读，避免侧边栏红点一直亮到下载为止
        If UnreadIds.Count > 0 Then
            RunInNewThread(
            Sub()
                For Each Id As String In UnreadIds
                    If Id = "" Then Continue For
                    Try
                        ModSocial.MarkActivityPackageRead(Id)
                    Catch ex As Exception
                        Logger.Warn(ex, "标记活动包已读失败")
                    End Try
                Next
            End Sub, "SocialPackageRead")
        End If
    End Sub

    Private Function BuildPackageCard(Item As JObject) As FrameworkElement
        Dim Card As New Border With {
            .CornerRadius = New CornerRadius(8), .Padding = New Thickness(14, 10, 14, 10),
            .Margin = New Thickness(0, 6, 0, 0),
            .BorderThickness = New Thickness(1),
            .BorderBrush = SocialBrush(Color.FromArgb(20, 0, 0, 0)),
            .Background = SocialBrush(Color.FromArgb(10, 0, 0, 0))}
        Dim Stack As New StackPanel
        Dim EventTitle As String = If(String.IsNullOrWhiteSpace(Item("eventTitle")?.ToString()), "活动",
                                      Item("eventTitle").ToString())
        Dim Name As String = If(String.IsNullOrWhiteSpace(Item("name")?.ToString()), "活动包",
                                Item("name").ToString())
        Dim Head As New StackPanel With {.Orientation = Orientation.Horizontal, .VerticalAlignment = VerticalAlignment.Center}
        Head.Children.Add(New TextBlock With {
            .Text = EventTitle & " · 活动包", .FontSize = 12.5, .FontWeight = FontWeights.SemiBold,
            .TextWrapping = TextWrapping.Wrap, .MaxWidth = 340,
            .Foreground = SocialBrush(Color.FromRgb(&H33, &H33, &H33))})
        If Item("read") IsNot Nothing AndAlso Not Item("read").ToObject(Of Boolean)() Then
            Head.Children.Add(SocialBadge("新", SocialBlue))
        End If
        Stack.Children.Add(Head)

        Dim Size As Long = 0
        If Item("size") IsNot Nothing Then Long.TryParse(Item("size").ToString(), Size)
        Dim ExpireAt As Long = 0
        If Item("expireAt") IsNot Nothing Then Long.TryParse(Item("expireAt").ToString(), ExpireAt)
        Stack.Children.Add(New TextBlock With {
            .Text = Name & "（" & PackageSizeText(Size) & " · " & PackageExpireText(ExpireAt) & "）",
            .FontSize = 11, .Opacity = 0.6, .TextWrapping = TextWrapping.Wrap,
            .Margin = New Thickness(0, 6, 0, 0)})

        Dim BtnDownload As New MyButton With {.Text = "下载", .Height = 28, .MinWidth = 72,
                                              .Margin = New Thickness(0, 10, 0, 0),
                                              .HorizontalAlignment = HorizontalAlignment.Left}
        AddHandler BtnDownload.Click, Sub() DownloadPackage(Item, BtnDownload)
        Stack.Children.Add(BtnDownload)
        Card.Child = Stack
        Return Card
    End Function

    Private Sub DownloadPackage(Item As JObject, Button As MyButton)
        Dim Id As String = If(Item("id")?.ToString(), "")
        If Id = "" Then Return
        Dim Name As String = If(Item("name")?.ToString(), "活动包")
        Dim Sha As String = If(Item("sha256")?.ToString(), "")
        Button.IsEnabled = False
        Button.Text = "下载中…"
        Hint("开始下载活动包：" & Name)
        RunInNewThread(
        Sub()
            Try
                Dim SavePath As String = ModSocial.DownloadActivityPackage(Id, Name, Sha)
                '整合包类活动包直接走 PCL 原生导入；其余类型仍只保存到下载目录
                Dim Extension As String = IO.Path.GetExtension(SavePath).ToLowerInvariant()
                Dim Installable As Boolean = (Extension = ".zip" OrElse Extension = ".mrpack")
                Dim Banner As String = If(Installable, "正在安装活动包：" & Name,
                                                    "活动包已保存到：" & SavePath)
                RunInUi(
                Sub()
                    Button.Text = If(Installable, "安装中…", "已下载")
                    Hint(Banner, HintType.Green)
                    If Not Installable Then
                        Try
                            System.Diagnostics.Process.Start("explorer.exe", "/select,""" & SavePath & """")
                        Catch
                            '打不开资源管理器不影响下载结果
                        End Try
                    End If
                End Sub)
                If Installable Then
                    Dim Install As LoaderCombo(Of String) = ModpackInstall(SavePath, Name)
                    If Install IsNot Nothing Then
                        Dim Packed As String = SavePath
                        Dim Settled As Boolean = False
                        Dim SettleLock As New Object()
                        '安装是异步加载器：必须等它收尾再删缓存包，否则解压时文件已被删除
                        Dim HandleInstallEnd As Action(Of LoadState) =
                            Sub(NewState As LoadState)
                                If NewState <> LoadState.Finished AndAlso
                                   NewState <> LoadState.Failed AndAlso
                                   NewState <> LoadState.Canceled Then Return
                                SyncLock SettleLock
                                    If Settled Then Return
                                    Settled = True
                                End SyncLock
                                Try
                                    IO.File.Delete(Packed)
                                Catch DeleteError As Exception
                                    Logger.Warn(DeleteError, "删除活动包缓存失败")
                                End Try
                                RunInUi(
                                Sub()
                                    Button.IsEnabled = (NewState <> LoadState.Finished)
                                    Button.Text = If(NewState = LoadState.Finished, "已安装", "下载")
                                    If NewState <> LoadState.Finished Then Hint("活动包安装未完成", HintType.Red)
                                End Sub)
                            End Sub
                        AddHandler Install.OnStateChangedThread,
                            Sub(Installer As LoaderBase, NewState As LoadState, OldState As LoadState)
                                HandleInstallEnd(NewState)
                            End Sub
                        '必须打开开关，否则 OnStateChangedThread 根本不会触发
                        Install.HasOnStateChangedThread = True
                        RunInThread(Sub() HandleInstallEnd(Install.State))
                    End If
                End If
            Catch ex As Exception
                RunInUi(
                Sub()
                    Button.IsEnabled = True
                    Button.Text = "下载"
                    Hint(ModSocial.FriendlyError(ex), HintType.Red)
                End Sub)
            End Try
        End Sub, "SocialPackageDownload")
    End Sub

    Private Function PackageSizeText(Size As Long) As String
        If Size <= 0 Then Return "大小未知"
        If Size >= 1024L * 1024 * 1024 Then Return Math.Round(Size / 1024.0 / 1024 / 1024, 2).ToString("0.##") & " GB"
        If Size >= 1024L * 1024 Then Return Math.Round(Size / 1024.0 / 1024, 1).ToString("0.#") & " MB"
        Return Math.Max(1, CLng(Math.Round(Size / 1024.0))).ToString() & " KB"
    End Function

    Private Function PackageExpireText(ExpireAt As Long) As String
        If ExpireAt <= 0 Then Return "3 天后清理"
        Dim Left As Long = ExpireAt - DateTimeOffset.UtcNow.ToUnixTimeSeconds()
        If Left <= 0 Then Return "已过期"
        Dim Days As Long = (Left + 86399) \ 86400
        Return "剩余 " & Days & " 天"
    End Function

#End Region
#Region "聊天"

    Private Sub OpenChat(PeerId As String, PeerName As String)
        If String.IsNullOrWhiteSpace(PeerId) Then Return
        CurrentPeer = PeerId
        CurrentPeerName = If(String.IsNullOrWhiteSpace(PeerName), "好友", PeerName)
        LastMessageId = 0
        LabChatName.Text = CurrentPeerName
        PanChatAvatar.Content = SocialAvatar(ModSocial.AvatarUrlOf(PeerId), 26, CurrentPeerName)
        PanChat.Visibility = Visibility.Visible
        PanChatList.Children.Clear()
        PanChatList.Children.Add(SocialLabel("正在加载聊天记录……"))
        LoadChat(0, True)
    End Sub

    Private Sub CloseChat()
        SyncLock ChatLock
            PendingChatReload = False
        End SyncLock
        PanChat.Visibility = Visibility.Collapsed
        CurrentPeer = ""
        CurrentPeerName = ""
        LastMessageId = 0
        PanChatList.Children.Clear()
    End Sub

    Private Sub BtnChatBack_Click() Handles BtnChatBack.Click
        If Sending Then Hint("消息正在发送，请稍候", HintType.Red)
        CloseChat()
        RefreshAll(Silent:=True)
    End Sub

    Private Sub LoadChat(AfterId As Long, Replace As Boolean)
        If String.IsNullOrWhiteSpace(CurrentPeer) Then Return
        SyncLock ChatLock
            If LoadingChat Then
                '正在加载时又来了新消息/刷新请求：记下待补拉，本次加载结束后自动再拉一次，避免连续消息被丢弃
                PendingChatReload = True
                Return
            End If
            LoadingChat = True
            PendingChatReload = False
        End SyncLock
        Dim Peer As String = CurrentPeer
        RunInNewThread(
        Sub()
            Try
                Dim Items As JArray = ModSocial.MessageList(Peer, AfterId)
                RunInUi(
                Sub()
                    If CurrentPeer <> Peer Then Return
                    If Replace Then PanChatList.Children.Clear()
                    If Replace AndAlso (Items Is Nothing OrElse Items.Count = 0) Then
                        PanChatList.Children.Add(SocialLabel("还没有聊天记录，打个招呼吧"))
                    Else
                        For Each Token As JToken In Items
                            Dim Message As JObject = TryCast(Token, JObject)
                            PanChatList.Children.Add(BuildBubble(Message))
                            Dim Id As Long
                            If Message IsNot Nothing AndAlso Long.TryParse(Message("id")?.ToString(), Id) AndAlso Id > LastMessageId Then
                                LastMessageId = Id
                            End If
                        Next
                        ScrollChatToEnd()
                    End If
                    '打开聊天时后端已把对方消息标为已读，同步导航与侧边栏数字
                    If Replace AndAlso FrmMain IsNot Nothing Then FrmMain.RefreshMessageBadge()
                End Sub)
            Catch ex As Exception
                Logger.Warn(ex, "加载聊天记录失败")
                RunInUi(
                Sub()
                    If CurrentPeer <> Peer OrElse Not Replace Then Return
                    PanChatList.Children.Clear()
                    PanChatList.Children.Add(SocialLabel(ModSocial.FriendlyError(ex)))
                End Sub)
            Finally
                Dim Reload As Boolean
                SyncLock ChatLock
                    LoadingChat = False
                    Reload = PendingChatReload
                    PendingChatReload = False
                End SyncLock
                If Reload Then
                    RunInUi(
                    Sub()
                        If PanChat.Visibility = Visibility.Visible AndAlso CurrentPeer = Peer Then
                            LoadChat(LastMessageId, False)
                        End If
                    End Sub)
                End If
            End Try
        End Sub, "SocialChat")
    End Sub

    Private Sub ScrollChatToEnd()
        Dispatcher.InvokeAsync(
            Sub() PanChatScroll.ScrollToEnd(), DispatcherPriority.Background)
    End Sub

    Private Function BuildBubble(Item As JObject) As FrameworkElement
        If Item Is Nothing Then Return New Grid()
        Dim Mine As Boolean = Item("mine") IsNot Nothing AndAlso Item("mine").ToObject(Of Boolean)()
        Dim Content As String = If(Item("content")?.ToString(), "")
        Dim Bubble As New Border With {
            .CornerRadius = New CornerRadius(8), .Padding = New Thickness(11, 7, 11, 7),
            .MaxWidth = 340, .Margin = New Thickness(0, 3, 0, 3),
            .HorizontalAlignment = If(Mine, HorizontalAlignment.Right, HorizontalAlignment.Left),
            .Background = If(Mine, SocialBrush(Color.FromArgb(38, 19, 112, 243)),
                             SocialBrush(Color.FromArgb(14, 0, 0, 0)))}
        Dim Stack As New StackPanel
        Stack.Children.Add(New TextBlock With {
            .Text = Content, .FontSize = 12.5, .TextWrapping = TextWrapping.Wrap,
            .Foreground = SocialBrush(Color.FromRgb(&H22, &H22, &H22))})
        Stack.Children.Add(New TextBlock With {
            .Text = FormatChatTime(Item("at")?.ToString()), .FontSize = 9.5, .Opacity = 0.45,
            .Margin = New Thickness(0, 3, 0, 0),
            .HorizontalAlignment = If(Mine, HorizontalAlignment.Right, HorizontalAlignment.Left)})
        Bubble.Child = Stack
        AttachBubbleMenu(Bubble, Item, Mine)
        Return Bubble
    End Function

    ''' <summary>
    ''' 气泡右键菜单：回复（引用该消息）、举报（仅对方消息）。
    ''' </summary>
    Private Sub AttachBubbleMenu(Bubble As FrameworkElement, Item As JObject, Mine As Boolean)
        Dim Menu As New ContextMenu
        Dim ReplyItem As New MenuItem With {.Header = "回复"}
        AddHandler ReplyItem.Click,
            Sub()
                Dim Text As String = If(Item("content")?.ToString(), "").Trim()
                If Text = "" Then Return
                TxtMessage.Text = "「" & Text & "」" & vbCrLf & "回复："
                TxtMessage.CaretIndex = TxtMessage.Text.Length
                TxtMessage.Focus()
            End Sub
        Menu.Items.Add(ReplyItem)
        Dim Id As Long
        If Not Mine AndAlso Item("id") IsNot Nothing AndAlso Long.TryParse(Item("id").ToString(), Id) AndAlso Id > 0 Then
            Dim ReportItem As New MenuItem With {.Header = "举报"}
            AddHandler ReportItem.Click, Sub() ReportChatMessage(Id)
            Menu.Items.Add(ReportItem)
        End If
        Bubble.ContextMenu = Menu
    End Sub

    Private Sub ReportChatMessage(MessageId As Long)
        Dim Choice As Integer = MyMsgBox(
            "请选择举报理由，举报内容会连同该条消息提交给社团管理员审核。",
            "举报私信", "骚扰辱骂", "广告刷屏", "违法信息")
        If Choice < 1 OrElse Choice > 3 Then Return
        Dim Reason As String = If(Choice = 1, "骚扰辱骂", If(Choice = 2, "广告刷屏", "违法信息"))
        RunInNewThread(
        Sub()
            Try
                ModSocial.ReportMessage(MessageId, Reason)
                RunInUi(Sub() Hint("举报已提交，管理员会尽快处理", HintType.Green))
            Catch ex As Exception
                RunInUi(Sub() Hint(ModSocial.FriendlyError(ex), HintType.Red))
            End Try
        End Sub, "SocialReport")
    End Sub

    Private Sub BtnSend_Click() Handles BtnSend.Click
        SendCurrentMessage()
    End Sub

    Private Sub TxtMessage_PreviewKeyDown(sender As Object, e As KeyEventArgs) Handles TxtMessage.PreviewKeyDown
        If e.Key <> Key.Enter Then Return
        e.Handled = True
        SendCurrentMessage()
    End Sub

    Private Sub SendCurrentMessage()
        If Sending OrElse String.IsNullOrWhiteSpace(CurrentPeer) Then Return
        Dim Content As String = TxtMessage.Text.Trim()
        If Content = "" Then Return
        Sending = True
        Dim Peer As String = CurrentPeer
        RunInNewThread(
        Sub()
            Try
                ModSocial.SendMessage(Peer, Content)
                RunInUi(
                Sub()
                    If CurrentPeer <> Peer Then Return
                    TxtMessage.Text = ""
                End Sub)
                LoadChat(LastMessageId, False)
            Catch ex As Exception
                RunInUi(Sub() Hint(ModSocial.FriendlyError(ex), HintType.Red))
            Finally
                Sending = False
            End Try
        End Sub, "SocialSend")
    End Sub

#End Region

    ''' <summary>Unix 秒转本地时间：今天只显示时分，更早的带日期。</summary>
    Private Function FormatChatTime(Value As String) As String
        Dim Stamp As Long
        If Not Long.TryParse(Value, Stamp) OrElse Stamp <= 0 Then Return ""
        Dim Local As DateTime = DateTimeOffset.FromUnixTimeSeconds(Stamp).LocalDateTime
        Return If(Local.Date = DateTime.Today, Local.ToString("HH:mm"), Local.ToString("MM-dd HH:mm"))
    End Function

End Class
