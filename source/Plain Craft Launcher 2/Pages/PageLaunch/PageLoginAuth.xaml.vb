Public Class PageLoginAuth
    Private IsFirstLoad As Boolean = True
    ''' <summary>
    ''' 刷新页面显示的所有信息。
    ''' </summary>
    Public Sub Reload(KeepInput As Boolean)
        '记住密码
        CheckRemember.Checked = Settings.Get(Of Boolean)("LoginRemember")
        If KeepInput AndAlso Not IsFirstLoad Then '避免第一次就以 KeepInput 的方式加载，导致文本框里没东西
            '保留输入，只刷新下拉框列表
            Dim Input As String = ComboName.Text
            ComboName.ItemsSource = If(Settings.Get(Of String)("LoginAuthEmail") = "", Nothing, Settings.Get(Of String)("LoginAuthEmail").Split("¨"))
            ComboName.Text = Input
        Else
            '不保留输入，刷新列表后自动选择第一项
            If Settings.Get(Of String)("LoginAuthEmail") = "" Then
                ComboName.ItemsSource = Nothing
            Else
                ComboName.ItemsSource = Settings.Get(Of String)("LoginAuthEmail").Split("¨")
                ComboName.Text = Settings.Get(Of String)("LoginAuthEmail").BeforeFirst("¨")
                If Settings.Get(Of Boolean)("LoginRemember") Then TextPass.Password = Settings.Get(Of String)("LoginAuthPass").BeforeFirst("¨").Trim
            End If
        End If
        IsFirstLoad = False
        ApplyAuthModeVisibility()
    End Sub
    Private Sub ApplyAuthModeVisibility()
        Dim IsNjit As Boolean = (GetAuthServer() = NjitAuthServer)
        ComboName.Visibility = If(IsNjit, Visibility.Collapsed, Visibility.Visible)
        LabEmail.Visibility = If(IsNjit, Visibility.Collapsed, Visibility.Visible)
        TextPass.Visibility = If(IsNjit, Visibility.Collapsed, Visibility.Visible)
        LabPass.Visibility = If(IsNjit, Visibility.Collapsed, Visibility.Visible)
        CheckRemember.Visibility = If(IsNjit, Visibility.Collapsed, Visibility.Visible)
        BtnLoginOnly.Visibility = If(IsNjit, Visibility.Collapsed, Visibility.Visible)
        PanNjitOauth.Visibility = If(IsNjit, Visibility.Visible, Visibility.Collapsed)
        If IsNjit Then
            BtnLink.Visibility = Visibility.Collapsed
        Else
            Dim Address As String = GetAuthRegister()
            BtnLink.Visibility = If(String.IsNullOrEmpty(New ValidateHttp().Validate(Address)), Visibility.Visible, Visibility.Collapsed)
        End If
    End Sub
    ''' <summary>
    ''' 获取当前页面的登录信息。
    ''' </summary>
    Public Shared Function GetLoginData() As McLoginServer
        '优先读取版本配置，为空时回落 MUA，避免拼出相对 URI
        Dim Server As String = GetAuthServer() & "/authserver"
        If FrmLoginAuth Is Nothing OrElse GetAuthServer() = NjitAuthServer Then
            Return New McLoginServer(McLoginType.Auth) With {.Token = "Auth", .BaseUrl = Server, .UserName = "", .Password = "", .Description = "Authlib-Injector", .Type = McLoginType.Auth}
        Else
            Return New McLoginServer(McLoginType.Auth) With {.Token = "Auth", .BaseUrl = Server, .UserName = FrmLoginAuth.ComboName.Text.Replace("¨", "").Trim, .Password = FrmLoginAuth.TextPass.Password.Replace("¨", "").Trim, .Description = "Authlib-Injector", .Type = McLoginType.Auth}
        End If
    End Function
    ''' <summary>
    ''' 当前页面的登录信息是否有效。
    ''' </summary>
    Public Shared Function IsVaild(LoginData As McLoginServer) As String
        If GetAuthServer() = NjitAuthServer Then
            '社团统一身份走皮肤站 Yggdrasil：缓存归属必须是皮肤站（与启动页 HasAuthCacheFor 判定一致）
            If HasAuthCacheFor(NjitAuthServer) Then Return ""
            Return "请先点击「使用 NJIT 账号授权登录」完成 OAuth 授权"
        End If
        If LoginData.UserName = "" Then Return "账号不能为空！"
        If LoginData.Password = "" Then Return "密码不能为空！"
        Return ""
    End Function
    Public Function IsVaild() As String
        Return IsVaild(GetLoginData())
    End Function

    '保存输入信息
    Private Sub ComboName_TextChanged(sender As Object, e As TextChangedEventArgs) Handles ComboName.TextChanged
        If sender.Text = "" Then TextPass.Password = ""
        If AniControlEnabled = 0 Then Settings.Set("CacheAuthAccess", "")  '迫使其不进行 Validate
    End Sub
    Private Sub TextPass_PasswordChanged(sender As Object, e As RoutedEventArgs) Handles TextPass.PasswordChanged
        If AniControlEnabled = 0 Then Settings.Set("CacheAuthAccess", "")
    End Sub
    Private Sub ComboName_SelectionChanged(sender As MyComboBox, e As SelectionChangedEventArgs) Handles ComboName.SelectionChanged
        If sender.SelectedIndex = -1 OrElse Not Settings.Get(Of Boolean)("LoginRemember") Then
            TextPass.Password = ""
        Else
            TextPass.Password = Settings.Get(Of String)("LoginAuthPass").ToString.Split("¨")(sender.SelectedIndex).Trim
        End If
    End Sub
    Private Sub CheckBoxChange(sender As MyCheckBox, e As Object) Handles CheckRemember.Change
        If AniControlEnabled = 0 Then Settings.Set(sender.Tag, sender.Checked)
    End Sub

    '链接处理
    Private Sub ComboName_TextChanged() Handles ComboName.TextChanged
        BtnLink.Content = If(ComboName.Text = "", "注册账号", "找回密码")
    End Sub
    Private Sub Btn_Click(sender As Object, e As EventArgs) Handles BtnLink.Click
        If GetAuthServer() = NjitAuthServer Then
            If Settings.Get(Of String)("NjitAuthMode") = "official" Then
                OpenWebsite(ClubHomepage & "/#club?tab=me")
            Else
                OpenWebsite(NjitSkinHomepage & "/")
            End If
            Return
        End If
        If BtnLink.Content = "注册账号" Then
            OpenWebsite(GetAuthRegister())
        Else
            Dim Website As String = GetAuthRegister()
            OpenWebsite(Website.Replace("/auth/register", "/auth/forgot"))
        End If
    End Sub
    '切换注册按钮可见性
    Private Sub ReloadRegisterButton() Handles Me.Loaded
        ApplyAuthModeVisibility()
    End Sub

    ''' <summary>
    ''' NJIT 社团统一身份：通过浏览器 OAuth 授权登录（PKCE），同时换取社团官网设备令牌。
    ''' </summary>
    Private Sub BtnNjitOauth_Click(sender As Object, e As MouseButtonEventArgs) Handles BtnNjitOauth.Click
        BtnNjitOauth.Text = "等待浏览器授权…（点击重新打开）"
        ModNJIT.StartNjitOauth()
    End Sub

    ''' <summary>
    ''' 只登录账号，不启动游戏。
    ''' </summary>
    Private Sub BtnLoginOnly_Click(sender As Object, e As MouseButtonEventArgs) Handles BtnLoginOnly.Click
        Dim LoginData As McLoginServer = GetLoginData()
        Dim Invalid As String = IsVaild(LoginData)
        If Invalid <> "" Then
            Hint(Invalid, HintType.Red)
            Return
        End If
        Dim IsMua As Boolean = LoginData.BaseUrl.StartsWithF(MuaAuthServer)
        BtnLoginOnly.IsEnabled = False
        BtnLoginOnly.Text = "正在登录…"
        RunInThread(
            Sub()
                Try
                    Dim Json As JObject = MuaAuthenticate(LoginData.BaseUrl, LoginData.UserName, LoginData.Password)
                    '写缓存和刷新界面必须回到 UI 线程，否则登录页读到的还是旧状态
                    RunInUiWait(
                        Sub()
                            ApplyAuthLogin(Json, LoginData.BaseUrl, LoginData.UserName, LoginData.Password)
                            BtnLoginOnly.Text = "登录"
                            BtnLoginOnly.IsEnabled = True
                            Hint("登录成功")
                            '登录后立刻切到头像页，显示账号与皮肤
                            FrmLaunchLeft?.RefreshPage(True, True)
                        End Sub)
                Catch ex As Exception
                    RunInUi(
                        Sub()
                            BtnLoginOnly.Text = "登录"
                            BtnLoginOnly.IsEnabled = True
                            Hint(ex.Message, HintType.Red)
                        End Sub)
                End Try
            End Sub)
    End Sub

End Class
