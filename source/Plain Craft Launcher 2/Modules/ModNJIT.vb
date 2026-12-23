Imports System.ServiceProcess
Imports System.Net.NetworkInformation

''' <summary>
''' NJIT MCL 定制模块：MUA 第三方登录与社团账号对接。
''' </summary>
Public Module ModNJIT

#Region "常量"

    ''' <summary>
    ''' MUA 第三方认证服务器地址（Yggdrasil API Root）。
    ''' 登录页会自行拼 /authserver，因此这里不能带 authserver 后缀。
    ''' </summary>
    Public Const MuaAuthServer As String = "https://skin.mualliance.ltd/api/yggdrasil"
    ''' <summary>
    ''' MUA 在登录页显示的名称。
    ''' </summary>
    Public Const MuaServerName As String = "MUA 用户中心"
    ''' <summary>
    ''' MUA 账号注册页面。
    ''' </summary>
    Public Const MuaRegisterUrl As String = "https://skin.mualliance.ltd/auth/register"

    ''' <summary>
    ''' 社团皮肤站（Blessing Skin）地址；NJIT 登录后的 Yggdrasil 认证与皮肤都由它提供。
    ''' 测试可用环境变量 NJITMCL_SKIN 覆盖。
    ''' </summary>
    Public ReadOnly Property NjitSkinHomepage As String
        Get
            Dim SkinOverride As String = Environment.GetEnvironmentVariable("NJITMCL_SKIN")
            If Not String.IsNullOrWhiteSpace(SkinOverride) Then Return SkinOverride.TrimEnd("/"c)
            Return "https://skin.njit-fkcy.top"
        End Get
    End Property

    ''' <summary>
    ''' NJIT 登录使用的 Yggdrasil API Root：
    ''' 通过本校学生验证（含存量账号）的账号走社团皮肤站；未通过的走官网角色（官网 Yggdrasil）。
    ''' </summary>
    Public ReadOnly Property NjitAuthServer As String
        Get
            If Settings.Get(Of String)("NjitAuthMode") = "official" Then
                Return ClubHomepage & "/api/yggdrasil"
            End If
            Return NjitSkinHomepage & "/api/yggdrasil"
        End Get
    End Property
    Public Const NjitServerName As String = "方块次元社团统一身份"
    Public Const NjitOauthClientId As String = "njitmcl-launcher"
    Public Const NjitOauthRedirect As String = "njitmcl://oauth"
    Public ReadOnly Property NjitRegisterUrl As String
        Get
            Return ClubHomepage & "/#login"
        End Get
    End Property

    ''' <summary>
    ''' 社团网站地址。测试时可用环境变量 NJITMCL_SITE 覆盖，发布版默认正式站。
    ''' </summary>
    Public ReadOnly Property ClubHomepage As String
        Get
            Dim SiteOverride As String = Environment.GetEnvironmentVariable("NJITMCL_SITE")
            If Not String.IsNullOrWhiteSpace(SiteOverride) Then Return SiteOverride.TrimEnd("/"c)
            Return "https://www.njit-fkcy.top"
        End Get
    End Property
    ''' <summary>
    ''' 注册与入服教程。
    ''' </summary>
    Public Const ClubGuideUrl As String = "https://www.njit-fkcy.top/#guidedetails?id=1"
    ''' <summary>
    ''' 社团反馈页面。
    ''' </summary>
    Public Const ClubFeedbackUrl As String = "https://www.njit-fkcy.top/#feedback"
    ''' <summary>
    ''' MUA 皮肤站。
    ''' </summary>
    Public Const MuaHomepage As String = "https://skin.mualliance.ltd/"

#End Region
#Region "MUA 登录"

    ''' <summary>
    ''' 是否已经使用 MUA 账号成功登录过。
    ''' </summary>
    Public Function IsMuaLoggedIn() As Boolean
        Return Settings.Get(Of Boolean)("MuaLoggedIn")
    End Function

    ''' <summary>
    ''' 是否允许使用社团资源下载：MUA 已登录，或正版已登录（有 AccessToken），二者有其一即可。
    ''' </summary>
    Public Function IsAccountAllowed() As Boolean
        If IsMuaLoggedIn() OrElse IsNjitLoggedIn() Then Return True
        If Not String.IsNullOrWhiteSpace(Settings.Get(Of String)("CacheMsV2Access")) Then Return True
        Return Settings.Get(Of McLoginType)("LoginType") = McLoginType.Ms
    End Function

    ''' <summary>
    ''' 是否已用社团统一身份（官网账号）登录过启动器。
    ''' </summary>
    Public Function IsNjitLoggedIn() As Boolean
        Return Settings.Get(Of Boolean)("NjitLoggedIn")
    End Function

    ''' <summary>
    ''' 将第三方登录配置指向 MUA，使当前版本启动时注入 authlib-injector。
    ''' 注意：不改写「登录方式」字段，让它保持用户选择的「正版登录或离线登录」。
    ''' </summary>
    Public Sub ApplyMuaAuthSettings()
        Settings.Set("NjitLoginMode", False)
        '版本已明确选择第三方登录（LittleSkin 等）时，不覆盖其认证服务器配置
        If McInstanceSelected IsNot Nothing AndAlso
           Settings.Get(Of Integer)("VersionServerLogin", Instance:=McInstanceSelected) = 4 Then
            Dim Custom As String = Settings.Get(Of String)("VersionServerAuthServer", Instance:=McInstanceSelected)
            If Not String.IsNullOrWhiteSpace(Custom) AndAlso Custom <> MuaAuthServer Then Return
        End If
        Settings.Set("CacheAuthServerServer", MuaAuthServer)
        Settings.Set("CacheAuthServerName", MuaServerName)
        Settings.Set("CacheAuthServerRegister", MuaRegisterUrl)
        If McInstanceSelected IsNot Nothing Then
            Settings.Set("VersionServerAuthServer", MuaAuthServer, Instance:=McInstanceSelected)
            Settings.Set("VersionServerAuthName", MuaServerName, Instance:=McInstanceSelected)
            Settings.Set("VersionServerAuthRegister", MuaRegisterUrl, Instance:=McInstanceSelected)
        End If
    End Sub

    ''' <summary>
    ''' 判断当前登录缓存是否属于指定的认证服务器（NJIT 与 MUA 共用同一组 CacheAuth* 字段）。
    ''' </summary>
    Public Function HasAuthCacheFor(Server As String) As Boolean
        If Settings.Get(Of String)("CacheAuthAccess") = "" Then Return False
        ' 其它第三方认证服务器按缓存归属判断
        Dim Cached As String = Settings.Get(Of String)("CacheAuthServerServer")
        If Server = NjitAuthServer Then
            ' NJIT 改走社团皮肤站后：旧版官网 Yggdrasil 的缓存不再视为已登录，需重新授权登录一次
            Return Settings.Get(Of Boolean)("NjitLoggedIn") AndAlso
                   Cached <> "" AndAlso String.Equals(Cached.TrimEnd("/"c), Server.TrimEnd("/"c), StringComparison.OrdinalIgnoreCase)
        End If
        If Server = MuaAuthServer Then Return Settings.Get(Of Boolean)("MuaLoggedIn")
        Return Cached <> "" AndAlso String.Equals(Cached.TrimEnd("/"c), Server.TrimEnd("/"c), StringComparison.OrdinalIgnoreCase)
    End Function

    ''' <summary>
    ''' 当前生效的认证服务器地址。
    ''' 版本明确启用第三方登录（VersionServerLogin = 4）时读取该版本的配置；
    ''' 其余情况（含 MUA 登录）固定为 MUA，避免配置为空拼出相对 URI。
    ''' </summary>
    Public Sub ApplyNjitAuthSettings()
        Settings.Set("NjitLoginMode", True)
        Settings.Set("CacheAuthServerServer", NjitAuthServer)
        Settings.Set("CacheAuthServerName", NjitServerName)
        Settings.Set("CacheAuthServerRegister", NjitRegisterUrl)
        If McInstanceSelected IsNot Nothing Then
            Settings.Set("VersionServerAuthServer", NjitAuthServer, Instance:=McInstanceSelected)
            Settings.Set("VersionServerAuthName", NjitServerName, Instance:=McInstanceSelected)
            Settings.Set("VersionServerAuthRegister", NjitRegisterUrl, Instance:=McInstanceSelected)
        End If
    End Sub

    Public Function GetAuthServer(Optional Target As McInstance = Nothing) As String
        Dim Instance As McInstance = If(Target, McInstanceSelected)
        If Instance IsNot Nothing AndAlso Settings.Get(Of Integer)("VersionServerLogin", Instance:=Instance) = 4 Then
            Dim Custom As String = Settings.Get(Of String)("VersionServerAuthServer", Instance:=Instance)
            If Not String.IsNullOrWhiteSpace(Custom) Then Return Custom
        End If
        If Settings.Get(Of Boolean)("NjitLoginMode") Then Return NjitAuthServer
        Return MuaAuthServer
    End Function

    ''' <summary>
    ''' 当前生效的认证服务器显示名：第三方登录读版本配置，其余固定为 MUA。
    ''' </summary>
    Public Function GetAuthName(Optional Target As McInstance = Nothing) As String
        Dim Instance As McInstance = If(Target, McInstanceSelected)
        If Instance IsNot Nothing AndAlso Settings.Get(Of Integer)("VersionServerLogin", Instance:=Instance) = 4 Then
            Dim Custom As String = Settings.Get(Of String)("VersionServerAuthName", Instance:=Instance)
            If Not String.IsNullOrWhiteSpace(Custom) Then Return Custom
        End If
        If Settings.Get(Of Boolean)("NjitLoginMode") Then Return NjitServerName
        Return MuaServerName
    End Function

    ''' <summary>
    ''' 当前生效的注册链接：第三方登录读版本配置，其余固定为 MUA。
    ''' </summary>
    Public Function GetAuthRegister(Optional Target As McInstance = Nothing) As String
        Dim Instance As McInstance = If(Target, McInstanceSelected)
        If Instance IsNot Nothing AndAlso Settings.Get(Of Integer)("VersionServerLogin", Instance:=Instance) = 4 Then
            Dim Custom As String = Settings.Get(Of String)("VersionServerAuthRegister", Instance:=Instance)
            If Not String.IsNullOrWhiteSpace(Custom) Then Return Custom
        End If
        If Settings.Get(Of Boolean)("NjitLoginMode") Then Return NjitRegisterUrl
        Return MuaRegisterUrl
    End Function

    ''' <summary>
    ''' 在 MUA 登录成功后记录状态。（MUA 密码不再落盘，仅保留登录状态与账号名）
    ''' </summary>
    Public Sub OnMuaLoginSuccess(UserName As String)
        Settings.Set("MuaLoggedIn", True)
        Settings.Set("MuaEmail", UserName)
        Settings.Set("NjitLoggedIn", False)
        ApplyMuaAuthSettings()
        '社团账号统一使用 NJIT 登录：切到 MUA 时同步停用社团账号会话（联机与社团生活回到未登录）
        ModSocial.Logout()
    End Sub

    ''' <summary>
    ''' 社团统一身份登录成功后记录状态。
    ''' 注意：不在这里清社团设备令牌（启动游戏校验/刷新登录时也会调用本方法，清掉会让联机/社团生活退出登录）；
    ''' 换账号时的旧令牌由 OAuth 登录流程在写入新令牌前显式清除。
    ''' </summary>
    Public Sub OnNjitLoginSuccess(UserName As String)
        Settings.Set("NjitLoggedIn", True)
        Settings.Set("NjitEmail", UserName)
        Settings.Set("MuaLoggedIn", False)
        ApplyNjitAuthSettings()
    End Sub

    ''' <summary>
    ''' 统一退出 NJIT 社团账号：清空 NJIT 登录缓存与社团设备令牌，刷新启动页、联机导航与社团生活。
    ''' 必须在 UI 线程调用。
    ''' </summary>
    Public Sub SignOutNjitAccount()
        Settings.Set("CacheAuthAccess", "")
        Settings.Set("CacheAuthClient", "")
        Settings.Set("CacheAuthUuid", "")
        Settings.Set("CacheAuthName", "")
        Settings.Set("CacheAuthUsername", "")
        Settings.Set("CacheAuthPass", "")
        Settings.Set("CacheAuthServerServer", "")
        Settings.Set("NjitLoggedIn", False)
        Settings.Set("MuaLoggedIn", False)
        '清掉上次登录加载器输入，避免 10 分钟内同账号重新登录复用到旧登录结果
        McLoginAuthLoader.Input = Nothing
        ModSocial.Logout()
        Try
            FrmLaunchLeft?.RefreshPage(False, True)
            FrmLaunchRight?.RefreshClubLife()
        Catch ex As Exception
            Logger.Warn(ex, "刷新启动页登录状态失败")
        End Try
        Try
            If FrmMain IsNot Nothing Then
                FrmMain.RefreshSocialModeNav()
                '退出后联机/社团生活不可用：若正停留在联机页，切回启动页，避免继续显示旧账号数据
                If FrmMain.PageCurrent = FormMain.PageType.Link Then FrmMain.PageChange(FormMain.PageType.Launch)
            End If
            If FrmSetupLeft IsNot Nothing Then FrmSetupLeft.RefreshLinkState()
        Catch ex As Exception
            Logger.Warn(ex, "刷新联机入口状态失败")
        End Try
    End Sub

    ''' <summary>
    ''' 打开浏览器发起 NJIT 社团统一身份 OAuth 授权（PKCE），回调通过 njitmcl://oauth 完成。
    ''' 必须在 UI 线程调用。
    ''' </summary>
    Public Sub StartNjitOauth()
        Dim State As String = RandomUrlToken(24)
        Dim Verifier As String = RandomUrlToken(48)
        Dim Challenge As String
        Using Sha = System.Security.Cryptography.SHA256.Create()
            Challenge = Base64UrlEncode(Sha.ComputeHash(System.Text.Encoding.ASCII.GetBytes(Verifier)))
        End Using
        Settings.Set("NjitOauthState", State)
        Settings.Set("NjitOauthVerifier", Verifier)
        Settings.Set("NjitOauthAt", EpochSeconds().ToString())
        Dim Query As String =
            "response_type=code" &
            "&client_id=" & Uri.EscapeDataString(NjitOauthClientId) &
            "&redirect_uri=" & Uri.EscapeDataString(NjitOauthRedirect) &
            "&scope=" & Uri.EscapeDataString("profile") &
            "&state=" & Uri.EscapeDataString(State) &
            "&code_challenge=" & Uri.EscapeDataString(Challenge) &
            "&code_challenge_method=S256"
        OpenWebsite(ClubHomepage & "/oauth/authorize?" & Query)
        Hint("已打开浏览器，请在浏览器中完成 NJIT 账号授权", HintType.Blue)
    End Sub

    ''' <summary>
    ''' 处理浏览器回跳的 njitmcl://oauth（带 code / state 参数）：
    ''' 用授权码 + PKCE 换 OAuth access_token，再换 Yggdrasil 会话与社团设备令牌，同步登录启动器和社团官网。
    ''' </summary>
    Public Sub HandleNjitOauthProtocol(Message As String)
        Try
            Dim Parsed As New Uri(Message)
            Dim Query As Dictionary(Of String, String) = ParseOauthQuery(Parsed.Query)
            Dim ErrorCode As String = If(Query.ContainsKey("error"), Query("error"), "")
            Dim Code As String = If(Query.ContainsKey("code"), Query("code"), "")
            Dim State As String = If(Query.ContainsKey("state"), Query("state"), "")
            Dim ExpectedState As String = If(Settings.Get(Of String)("NjitOauthState"), "")
            Dim Verifier As String = If(Settings.Get(Of String)("NjitOauthVerifier"), "")
            Dim IssuedAt As Long = 0
            Long.TryParse(If(Settings.Get(Of String)("NjitOauthAt"), ""), IssuedAt)
            Settings.Set("NjitOauthState", "")
            Settings.Set("NjitOauthVerifier", "")
            Settings.Set("NjitOauthAt", "")
            If ErrorCode <> "" Then
                RunInUi(Sub() Hint(If(ErrorCode = "access_denied", "已取消 NJIT 账号授权", "NJIT 授权失败：" & ErrorCode), HintType.Red))
                Return
            End If
            If String.IsNullOrWhiteSpace(ExpectedState) OrElse String.IsNullOrWhiteSpace(Verifier) OrElse
               Not String.Equals(ExpectedState, State, StringComparison.Ordinal) OrElse
               (EpochSeconds() - IssuedAt) > 600 OrElse (EpochSeconds() - IssuedAt) < 0 Then
                RunInUi(Sub() Hint("NJIT 授权请求已过期或状态不匹配，请重新点击登录", HintType.Red))
                Return
            End If
            If String.IsNullOrWhiteSpace(Code) Then
                RunInUi(Sub() Hint("NJIT 授权没有返回授权码，请重试", HintType.Red))
                Return
            End If
            RunInNewThread(
            Sub()
                Try
                    Do While FrmMain Is Nothing
                        Thread.Sleep(200)
                    Loop
                    Dim TokenBody As New JObject(
                        New JProperty("grant_type", "authorization_code"),
                        New JProperty("client_id", NjitOauthClientId),
                        New JProperty("code", Code),
                        New JProperty("redirect_uri", NjitOauthRedirect),
                        New JProperty("code_verifier", Verifier))
                    Dim TokenText As String = NetRequestByClient(ClubHomepage & "/oauth/token", HttpMethod.Post,
                        Content:=TokenBody.ToString(Newtonsoft.Json.Formatting.None),
                        ContentType:="application/json; charset=utf-8", RequireJson:=True, Timeout:=15000)
                    Dim OAuthJson As JObject = TokenText.DeserializeJson()
                    Dim OAuthAccess As String = OAuthJson?("access_token")?.ToString()
                    If String.IsNullOrWhiteSpace(OAuthAccess) Then Throw New Exception("授权服务没有返回 OAuth 令牌")
                    Dim SessionText As String = NetRequestByClient(ClubHomepage & "/api/launcher/oauth/session", HttpMethod.Post,
                        Content:="{}", Headers:={{"Authorization", "Bearer " & OAuthAccess}},
                        ContentType:="application/json; charset=utf-8", RequireJson:=True, Timeout:=20000)
                    Dim SessionJson As JObject = SessionText.DeserializeJson()
                    If SessionJson Is Nothing Then Throw New Exception("会话服务没有返回数据")
                    If SessionJson("success") IsNot Nothing AndAlso Not SessionJson("success").ToObject(Of Boolean)() Then
                        Throw New Exception(If(SessionJson("message")?.ToString(), SessionJson("error")?.ToString(), "授权登录失败"))
                    End If
                    Dim DisplayName As String = If(SessionJson("username")?.ToString(), "")
                    Dim SkinEligible As Boolean = False
                    If SessionJson("skinEligible") IsNot Nothing Then
                        Try
                            SkinEligible = SessionJson("skinEligible").ToObject(Of Boolean)()
                        Catch
                            SkinEligible = False
                        End Try
                    End If
                    Dim SkinSessionJson As JObject = Nothing
                    If SkinEligible Then
                        ' 已通过本校学生验证（含存量账号）：用同一个 OAuth 令牌向社团皮肤站换取 Yggdrasil 会话（角色与皮肤来自皮肤站）
                        Dim SkinSessionText As String = NetRequestByClient(NjitSkinHomepage & "/api/yggdrasil/njit/session", HttpMethod.Post,
                            Content:="{}", Headers:={{"Authorization", "Bearer " & OAuthAccess}},
                            ContentType:="application/json; charset=utf-8", RequireJson:=True, Timeout:=20000)
                        SkinSessionJson = SkinSessionText.DeserializeJson()
                        If SkinSessionJson Is Nothing Then Throw New Exception("皮肤站会话服务没有返回数据")
                    End If
                    RunInUi(
                    Sub()
                        ' 换账号时先清掉旧社团设备令牌，随后写入官网会话下发的新令牌
                        ModSocial.Logout()
                        If SkinEligible Then
                            Settings.Set("NjitAuthMode", "skin")
                            ApplyAuthLogin(SkinSessionJson, NjitAuthServer.TrimEnd("/"c) & "/authserver", DisplayName, "")
                        Else
                            ' 未通过本校学生验证：走官网角色（官网 Yggdrasil 会话）
                            Settings.Set("NjitAuthMode", "official")
                            ApplyAuthLogin(SessionJson, NjitAuthServer.TrimEnd("/"c) & "/authserver", DisplayName, "")
                        End If
                        If SessionJson("token") IsNot Nothing Then
                            Try
                                ModSocial.ApplyDeviceToken(SessionJson)
                            Catch ex As Exception
                                Logger.Warn(ex, "保存社团官网设备令牌失败")
                            End Try
                        End If
                        Hint(If(SkinEligible, "社团统一身份登录成功，已同步登录社团官网", "社团统一身份登录成功（未通过本校学生验证，使用官网角色）"), HintType.Green)
                        FrmLaunchLeft?.SwitchToNjitLogin()
                        FrmLaunchRight?.RefreshClubLife()
                    End Sub)
                Catch ex As Exception
                    Logger.Warn(ex, "NJIT OAuth 登录失败")
                    Dim Reason As String = ex.Message
                    If TypeOf ex Is HttpRequestCodeException Then
                        Try
                            Dim ErrorJson As JObject = CType(ex, HttpRequestCodeException).Response?.Trim().DeserializeJson()
                            Dim ParsedReason As String = If(ErrorJson?("errorMessage")?.ToString(),
                                If(ErrorJson?("message")?.ToString(),
                                    If(ErrorJson?("error_description")?.ToString(), ErrorJson?("error")?.ToString())))
                            If Not String.IsNullOrWhiteSpace(ParsedReason) Then Reason = ParsedReason
                        Catch
                        End Try
                    End If
                    RunInUi(Sub() Hint("NJIT 授权登录失败：" & Reason, HintType.Red))
                End Try
            End Sub, "NjitOauth")
        Catch ex As Exception
            Logger.Warn(ex, "解析 NJIT OAuth 回调失败")
            RunInUi(Sub() Hint("NJIT 授权回调处理失败：" & ex.Message, HintType.Red))
        End Try
    End Sub

    ''' <summary>
    ''' 启动器启动时自动检查学生验证状态：当前以官网角色（NjitAuthMode=official）登录的账号，
    ''' 若后来通过了学生验证，则用设备令牌向官网换取短期 OAuth 令牌，再向社团皮肤站换取 Yggdrasil 会话并热切到皮肤站。
    ''' 失败静默忽略，保持官网角色登录。
    ''' </summary>
    Public Sub CheckVerificationHotSwitchOnStartup()
        If Not IsNjitLoggedIn() Then Return
        If Settings.Get(Of String)("NjitAuthMode") <> "official" Then Return
        Dim DeviceToken As String = ModSocial.DeviceToken
        If String.IsNullOrWhiteSpace(DeviceToken) Then Return
        RunInNewThread(
        Sub()
            Try
                Dim StatusText As String = NetRequestByClient(ClubHomepage & "/api/launcher/skin-session-token", HttpMethod.Post,
                    Content:="{}", Headers:={{"Authorization", "Bearer " & DeviceToken}},
                    ContentType:="application/json; charset=utf-8", RequireJson:=True, Timeout:=15000, MakeLog:=False)
                Dim StatusJson As JObject = StatusText.DeserializeJson()
                If StatusJson Is Nothing OrElse StatusJson("success")?.ToObject(Of Boolean)() = False Then Return
                If StatusJson("skinEligible")?.ToObject(Of Boolean)() <> True Then Return
                Dim SkinToken As String = StatusJson("oauthAccessToken")?.ToString()
                If String.IsNullOrWhiteSpace(SkinToken) Then Return
                Dim DisplayName As String = If(StatusJson("displayName")?.ToString(), Settings.Get(Of String)("NjitEmail"))
                Dim SkinSessionText As String = NetRequestByClient(NjitSkinHomepage & "/api/yggdrasil/njit/session", HttpMethod.Post,
                    Content:="{}", Headers:={{"Authorization", "Bearer " & SkinToken}},
                    ContentType:="application/json; charset=utf-8", RequireJson:=True, Timeout:=20000, MakeLog:=False)
                Dim SkinSessionJson As JObject = SkinSessionText.DeserializeJson()
                If SkinSessionJson Is Nothing OrElse SkinSessionJson("accessToken") Is Nothing Then Return
                RunInUi(
                Sub()
                    Try
                        ' 期间用户可能已退出或重新授权其他账号，只有仍处于官网角色模式且设备令牌未变化的同一账号才应用结果
                        If Settings.Get(Of String)("NjitAuthMode") <> "official" OrElse Not IsNjitLoggedIn() Then Return
                        If Not String.Equals(ModSocial.DeviceToken, DeviceToken, StringComparison.Ordinal) Then Return
                        Settings.Set("NjitAuthMode", "skin")
                        ApplyAuthLogin(SkinSessionJson, NjitAuthServer.TrimEnd("/"c) & "/authserver", DisplayName, "")
                        Hint("已通过学生身份验证，已自动切换到社团皮肤站登录", HintType.Green)
                        FrmLaunchLeft?.RefreshPage(False, True)
                        FrmLaunchRight?.RefreshClubLife()
                    Catch ex As Exception
                        Logger.Warn(ex, "自动切换皮肤站登录失败")
                    End Try
                End Sub)
            Catch ex As Exception
                Logger.Info($"启动时检查学生验证状态失败（保持官网角色）：{ex.Message}")
            End Try
        End Sub, "NJITVerificationCheck", ThreadPriority.Lowest)
    End Sub

    Private Function Base64UrlEncode(Data As Byte()) As String
        Return Convert.ToBase64String(Data).TrimEnd("="c).Replace("+", "-").Replace("/", "_")
    End Function

    Private Function RandomUrlToken(ByteCount As Integer) As String
        Dim Buffer(ByteCount - 1) As Byte
        Using Rng = System.Security.Cryptography.RandomNumberGenerator.Create()
            Rng.GetBytes(Buffer)
        End Using
        Return Base64UrlEncode(Buffer)
    End Function

    Private Function EpochSeconds() As Long
        Return CLng((DateTime.UtcNow - New DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds)
    End Function

    Private Function ParseOauthQuery(Query As String) As Dictionary(Of String, String)
        Dim Result As New Dictionary(Of String, String)(StringComparer.Ordinal)
        If String.IsNullOrWhiteSpace(Query) Then Return Result
        For Each Pair As String In Query.TrimStart("?"c).Split("&"c)
            If String.IsNullOrEmpty(Pair) Then Continue For
            Dim Index As Integer = Pair.IndexOf("="c)
            Dim Key As String = If(Index >= 0, Pair.Substring(0, Index), Pair)
            Dim Value As String = If(Index >= 0, Pair.Substring(Index + 1), "")
            Result(Uri.UnescapeDataString(Key.Replace("+", " "))) = Uri.UnescapeDataString(Value.Replace("+", " "))
        Next
        Return Result
    End Function

    ''' <summary>
    ''' 把启动器里的登录凭证交给社团网站，返回一次性登录码。必须在后台线程调用。
    ''' 正版与 MUA 身份可以同时带上，网站分别校验后自动绑定到同一个账号。
    ''' </summary>
    Public Function RequestSiteLogin(MojangAccess As String, MojangUuid As String, MojangName As String,
                                     Optional MuaAccess As String = "", Optional MuaUuid As String = "",
                                     Optional MuaName As String = "", Optional MuaUserName As String = "") As String
        Dim Json As JObject = RequestSiteLoginFull(MojangAccess, MojangUuid, MojangName,
                                                   MuaAccess, MuaUuid, MuaName, MuaUserName)
        Dim Code As String = Json("code")?.ToString()
        If String.IsNullOrWhiteSpace(Code) Then Throw New Exception("网站没有返回登录码")
        Return Code
    End Function

    ''' <summary>
    ''' 提交登录凭证并返回完整结果：code 供浏览器换取会话，token 为联机设备令牌。
    ''' 服务端在绑定启动器时直接签发设备令牌，启动器无需再单独做一次授权。
    ''' </summary>
    Public Function RequestSiteLoginFull(MojangAccess As String, MojangUuid As String, MojangName As String,
                                         Optional MuaAccess As String = "", Optional MuaUuid As String = "",
                                         Optional MuaName As String = "", Optional MuaUserName As String = "") As JObject
        Dim Request As New JObject()
        If Not String.IsNullOrWhiteSpace(MojangAccess) Then
            Request("mojang") = New JObject(
                New JProperty("accessToken", MojangAccess),
                New JProperty("uuid", If(MojangUuid, "")),
                New JProperty("name", If(MojangName, "")))
        End If
        If Not String.IsNullOrWhiteSpace(MuaAccess) Then
            Request("mua") = New JObject(
                New JProperty("accessToken", MuaAccess),
                New JProperty("uuid", If(MuaUuid, "")),
                New JProperty("name", If(MuaName, "")),
                New JProperty("username", If(MuaUserName, "")))
        End If
        If Request.Count = 0 Then Throw New Exception("请先在启动器登录正版或 MUA 账号")
        Dim JsonText As String = NetRequestByClient(ClubHomepage & "/api/account/launcher-login", HttpMethod.Post,
            Content:=Request.ToString(Newtonsoft.Json.Formatting.None),
            Headers:={{"Accept-Language", "zh-CN"}},
            ContentType:="application/json; charset=utf-8", RequireJson:=True, Timeout:=20000)
        Dim Json As JObject = JsonText.DeserializeJson()
        'MUA 的 refresh 会轮换 accessToken，网站把新值带回来，写回缓存避免下次失效
        Dim NewMua As String = Json("muaAccessToken")?.ToString()
        If Not String.IsNullOrWhiteSpace(NewMua) Then Settings.Set("CacheAuthAccess", NewMua)
        Return Json
    End Function

    ''' <summary>
    ''' 请求第三方认证服务器完成账号认证。会阻塞，必须在后台线程调用。
    ''' </summary>
    ''' <param name="BaseUrl">认证服务器地址，形如 https://…/authserver。</param>
    Public Function MuaAuthenticate(BaseUrl As String, UserName As String, Password As String) As JObject
        If String.IsNullOrWhiteSpace(UserName) Then Throw New Exception("账号不能为空")
        If String.IsNullOrWhiteSpace(Password) Then Throw New Exception("密码不能为空")
        If String.IsNullOrWhiteSpace(BaseUrl) Then Throw New Exception("还没有配置认证服务器地址")
        Dim Request As New JObject(
            New JProperty("agent", New JObject(New JProperty("name", "Minecraft"), New JProperty("version", 1))),
            New JProperty("username", UserName.Trim),
            New JProperty("password", Password),
            New JProperty("requestUser", True))
        Dim JsonText As String = ""
        Dim LastError As Exception = Nothing
        'MUA 服务器较慢时 10 秒默认超时不够，这里用单次 25 秒、最多两次
        For Attempt As Integer = 1 To 2
            Try
                JsonText = NetRequestByClient(BaseUrl.TrimEnd("/"c) & "/authenticate", HttpMethod.Post,
                    Content:=Request.ToString(Newtonsoft.Json.Formatting.None),
                    Headers:={{"Accept-Language", "zh-CN"}},
                    ContentType:="application/json; charset=utf-8", RequireJson:=True, Timeout:=25000)
                LastError = Nothing
                Exit For
            Catch ex As HttpRequestCodeException
                '服务器明确回绝时直接显示它给出的原因，不做无意义重试
                Dim Reason As String = ""
                Try
                    Reason = If(ex.Response?.Trim().DeserializeJson()?("errorMessage")?.ToString(), "")
                Catch
                End Try
                Throw New Exception(If(Reason <> "", Reason, ex.Message))
            Catch ex As Exception
                LastError = ex
                Logger.Warn(ex, $"MUA 认证请求失败（第 {Attempt} 次）")
            End Try
        Next
        If LastError IsNot Nothing Then Throw New Exception("连接认证服务器失败，请检查网络后重试：" & LastError.Message)
        Dim Json As JObject = JsonText.DeserializeJson()
        Dim Profiles = Json("availableProfiles")
        If Profiles Is Nothing OrElse Profiles.Count = 0 Then Throw New Exception("该账号还没有创建角色，请先在用户中心创建角色")
        Return Json
    End Function

    ''' <summary>
    ''' 把认证结果写入登录缓存。必须在 UI 线程调用，否则登录页读到的仍是旧状态。
    ''' </summary>
    Public Sub ApplyAuthLogin(Json As JObject, BaseUrl As String, UserName As String, Password As String)
        If Json Is Nothing Then Throw New Exception("认证服务器没有返回数据")
        Dim AccessToken As String = Json("accessToken")?.ToString()
        Dim ClientToken As String = Json("clientToken")?.ToString()
        If String.IsNullOrWhiteSpace(AccessToken) Then Throw New Exception("认证服务器未返回登录凭证，请稍后再试")
        Dim Profiles = Json("availableProfiles")
        If Profiles Is Nothing OrElse Profiles.Count = 0 Then Throw New Exception("该账号还没有创建角色，请先在用户中心创建角色")
        Dim Profile = If(Json("selectedProfile"), Profiles(0))
        Dim ProfileId As String = Profile?("id")?.ToString()
        Dim ProfileName As String = Profile?("name")?.ToString()
        If String.IsNullOrWhiteSpace(ProfileId) OrElse String.IsNullOrWhiteSpace(ProfileName) Then
            Throw New Exception("认证服务器返回的角色信息不完整，请稍后再试")
        End If
        Settings.Set("CacheAuthAccess", AccessToken)
        '记录缓存归属的认证服务器（NJIT 与 MUA 共用 CacheAuth* 字段，切换登录方式时用于判断）
        Dim AuthRoot As String = BaseUrl.TrimEnd("/"c)
        If AuthRoot.EndsWith("/authserver", StringComparison.OrdinalIgnoreCase) Then
            AuthRoot = AuthRoot.Substring(0, AuthRoot.Length - "/authserver".Length)
        End If
        Settings.Set("CacheAuthServerServer", AuthRoot)
        If Not String.IsNullOrWhiteSpace(ClientToken) Then Settings.Set("CacheAuthClient", ClientToken)
        Settings.Set("CacheAuthUuid", ProfileId)
        Settings.Set("CacheAuthName", ProfileName)
        Settings.Set("CacheAuthUsername", UserName.Trim)
        Settings.Set("CacheAuthPass", Password)
        '记住账号，下次打开登录页可以直接带出
        Settings.Set("LoginAuthEmail", UserName.Trim)
        If Settings.Get(Of Boolean)("LoginRemember") Then Settings.Set("LoginAuthPass", Password)
        If BaseUrl.StartsWithF(MuaAuthServer) Then OnMuaLoginSuccess(UserName.Trim)
        If BaseUrl.StartsWithF(NjitAuthServer) Then OnNjitLoginSuccess(UserName.Trim)
        '官网统一身份登录会一并下发社团设备令牌，启动器直接进入社团账号已登录态（仅 NJIT 登录才承认）
        If BaseUrl.StartsWithF(NjitAuthServer) AndAlso Not String.IsNullOrWhiteSpace(Json("token")?.ToString()) Then
            Try
                ModSocial.ApplyDeviceToken(Json)
            Catch ex As Exception
                Logger.Warn(ex, "保存社团官网设备令牌失败")
            End Try
        End If
    End Sub

#End Region

#Region "服务器整合包"

    ''' <summary>
    ''' 社团站点的整合包接口地址（可用环境变量 PCL_PACK_API 指向测试站）。
    ''' </summary>
    Public ReadOnly PackApiUrl As String =
        WithPackVersion(If(Environment.GetEnvironmentVariable("PCL_PACK_API"), ClubHomepage & "/api/launcher/servers"))

    ''' <summary>
    ''' 给接口地址附加缓存版本参数。
    ''' 旧版启动器会在本地留下 CacheCow 缓存，文件一旦损坏，服务端改 no-store 也删不掉，
    ''' 因此用参数换一个缓存键，让残留的坏缓存永久失效。
    ''' </summary>
    Private Function WithPackVersion(Url As String) As String
        Return Url & If(Url.Contains("?"), "&", "?") & "pack=2"
    End Function

    ''' <summary>
    ''' 拉取在档服务器与整合包列表。
    ''' </summary>
    Public Function FetchPackServers() As JArray
        Dim RequestHeaders(,) As String = Nothing
        If Not String.IsNullOrWhiteSpace(ModSocial.DeviceToken) Then
            ReDim RequestHeaders(0, 1)
            RequestHeaders(0, 0) = "Authorization"
            RequestHeaders(0, 1) = "Bearer " & ModSocial.DeviceToken
        End If
        Dim Raw As String = NetRequestByClientRetry(PackApiUrl, Headers:=RequestHeaders, RequireJson:=True)
        Dim Json As JObject = Raw.DeserializeJson()
        Return If(TryCast(Json("servers"), JArray), New JArray())
    End Function

#Region "整合包源预热"

    ''' <summary>校内整合包源是否可达（后台预热结果）。</summary>
    Public Property CampusSourceReachable As Boolean = False

    ''' <summary>是否已完成一次校内源探测；未探测时不能把 CampusSourceReachable=False 当成「不可用」。</summary>
    Public Property CampusSourceProbed As Boolean = False

    Private ReadOnly WarmLock As New Object()

    ''' <summary>预热测得的 GitHub 直链速度（字节/秒）。中转不再测速。</summary>
    Public Property PackDirectSpeed As Double = 0

    ''' <summary>直链测速用的样本文件（跟随当前版本号）。</summary>
    Private ReadOnly WarmTestUrl As String = $"https://github.com/njit-fkcy/PCL-NJITMCL/releases/download/v{VersionBaseName}/PCL-NJITMCL.exe"

    Private Property PackWarmStamp As Long = 0
    Private Const PackWarmTtlMs As Long = 600000L
    ''' <summary>直链测不通时的预热有效期：短一些，网络恢复后能尽快重新测速。</summary>
    Private Const PackWarmFailTtlMs As Long = 60000L

    ''' <summary>作废预热结果（下载失败时调用），下次选源会重新测直链。</summary>
    Public Sub InvalidatePackWarm()
        SyncLock WarmLock
            PackWarmStamp = 0
        End SyncLock
    End Sub

    ''' <summary>后台静默预热：先探校内源，通就直接用校内；不通才预热 GitHub 优选并测一次直链。</summary>
    Public Sub WarmPackSources()
        RunInNewThread(
        Sub()
            Try
                Dim Reachable As Boolean = ProbeCampusSource()
                SyncLock WarmLock
                    CampusSourceReachable = Reachable
                    CampusSourceProbed = True
                    PackWarmStamp = Environment.TickCount
                End SyncLock
                If Reachable Then
                    Logger.Info("整合包源预热：校内源可用，优先校内")
                    Return
                End If
                '先测直链：走社团服务器换签名地址，不依赖 github.com 主站，启动初期就能出结果
                Dim Direct As Double = MeasurePackSource(WarmTestUrl, 15000)
                If Direct < 1048576.0 Then
                    Dim Retry As Double = MeasurePackSource(WarmTestUrl, 15000)
                    If Retry > Direct Then Direct = Retry
                End If
                SyncLock WarmLock
                    PackDirectSpeed = Direct
                End SyncLock
                Logger.Info($"整合包源预热：GitHub 直链 {Direct / 1024:F0} KB/s")
                '再预热 IP 优选，供后续本地代理连接使用
                Logger.Info("整合包源预热：开始 GitHub IP 优选")
                ModGithubIp.GetRanked("github.com")
                ModGithubIp.GetRanked("release-assets.githubusercontent.com")
            Catch ex As Exception
                Logger.Warn(ex, "整合包源预热失败")
            End Try
        End Sub, "PackWarm")
    End Sub

    ''' <summary>探测校内源是否可达：3 秒内能拿到响应就算通。</summary>
    Private Function ProbeCampusSource() As Boolean
        Try
            Dim Req As Net.HttpWebRequest = DirectCast(Net.WebRequest.Create("https://wg.njit-fkcy.top/modpacks/"), Net.HttpWebRequest)
            Req.Method = "HEAD"
            Req.Timeout = 3000
            Req.ReadWriteTimeout = 3000
            Using Resp As Net.HttpWebResponse = DirectCast(Req.GetResponse(), Net.HttpWebResponse)
                Return CInt(Resp.StatusCode) < 500
            End Using
        Catch
            Return False
        End Try
    End Function

    ''' <summary>是否为校园内网的整合包源。</summary>
    Public Function IsCampusUrl(Url As String) As Boolean
        If String.IsNullOrWhiteSpace(Url) Then Return False
        Return Url.IndexOf("wg.njit-fkcy.top", StringComparison.OrdinalIgnoreCase) >= 0
    End Function

#End Region
#End Region

    Private Function PackWarmValid() As Boolean
        SyncLock WarmLock
            If PackWarmStamp <= 0 Then Return False
            Dim Ttl As Long = If(PackDirectSpeed > 0, PackWarmTtlMs, PackWarmFailTtlMs)
            Return CLng(Environment.TickCount) - PackWarmStamp < Ttl
        End SyncLock
    End Function

    ''' <summary>
    ''' 实测单个下载源的速率（字节/秒），失败返回 0。取前 4 MB 计时，连接与跳转耗时不计入。
    ''' 仅用于 GitHub 直链；中转不再测速。
    ''' </summary>
    Public Function MeasurePackSource(Url As String, TimeoutMs As Integer) As Double
        Try
            Dim Target As String = Url
            If Target.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase) Then
                Dim Resolved As String = ResolveGithubAssetUrl(Target)
                '一律走签名地址：解析不出来说明社团服务器或数据面当时不可用，再去打被墙的主站只会白等
                If Resolved = "" Then Return 0
                Target = Resolved
            End If
            Dim Req As Net.HttpWebRequest = DirectCast(Net.WebRequest.Create(Target), Net.HttpWebRequest)
            Req.Method = "GET"
            Req.Proxy = ModGithubProxy.Proxy
            Req.Timeout = TimeoutMs
            Req.ReadWriteTimeout = TimeoutMs
            Req.AllowAutoRedirect = True
            Req.UserAgent = $"PCL2/{VersionBaseName}.{CInt(BuildType)}"
            Req.AddRange(0, 4194303)
            Using Resp As Net.HttpWebResponse = DirectCast(Req.GetResponse(), Net.HttpWebResponse)
                Dim Code As Integer = CInt(Resp.StatusCode)
                If Code < 200 OrElse Code >= 400 Then Return 0
                '建连、302 跳转、TLS 握手不计入：这里要的是吞吐，不是首字节延迟
                Dim Watch As Stopwatch = Stopwatch.StartNew()
                Using Stream As IO.Stream = Resp.GetResponseStream()
                    Dim Buffer(65535) As Byte
                    Dim ReadTotal As Long = 0
                    Do While ReadTotal < 4194304 AndAlso Watch.ElapsedMilliseconds < TimeoutMs
                        Dim Count As Integer = Stream.Read(Buffer, 0, Buffer.Length)
                        If Count <= 0 Then Exit Do
                        ReadTotal += Count
                    Loop
                    Dim Elapsed As Long = Math.Max(1L, Watch.ElapsedMilliseconds)
                    If ReadTotal <= 0 Then Return 0
                    Return ReadTotal * 1000.0 / Elapsed
                End Using
            End Using
        Catch
            Return 0
        End Try
    End Function

    ''' <summary>
    ''' 返回下载顺序：校内源能 ping 通就优先内网（不测速）；否则 GitHub 优选成功用 GitHub，再否则 CDN。
    ''' 其余源仅作兜底。
    ''' </summary>
    Public Function RankPackSources(Urls As List(Of String)) As List(Of String)
        If Urls Is Nothing OrElse Urls.Count = 0 Then Return New List(Of String)

        Dim Campus As New List(Of String)
        Dim Github As New List(Of String)
        Dim Cdn As New List(Of String)
        Dim Rest As New List(Of String)
        For Each One As String In Urls
            If String.IsNullOrWhiteSpace(One) Then Continue For
            If IsCampusUrl(One) Then
                Campus.Add(One)
            ElseIf IsGithubDirectUrl(One) Then
                Github.Add(One)
            ElseIf One.ToLowerInvariant().Contains("cdn.njitmc.club") Then
                Cdn.Add(One)
            Else
                Rest.Add(One)
            End If
        Next

        '校内源只做可达性探测（等于 ping），通就优先，不测速
        Dim CampusReady As Boolean = False
        If Campus.Count > 0 Then
            If Not CampusSourceProbed Then
                CampusSourceReachable = ProbeCampusSource()
                CampusSourceProbed = True
            End If
            CampusReady = CampusSourceReachable
        End If

        '校内不可达时才判断 GitHub 优选；内网可用时不再测 GitHub
        Dim GithubReady As Boolean = False
        If Not CampusReady AndAlso Github.Count > 0 Then
            Dim DirectSpeed As Double = If(PackWarmValid(), PackDirectSpeed, MeasurePackSource(Github(0), 8000))
            GithubReady = DirectSpeed > 0
        End If

        Dim Groups As New List(Of List(Of String))
        If CampusReady Then Groups.Add(Campus)
        If GithubReady Then Groups.Add(Github)
        Groups.Add(Cdn)
        If Not CampusReady Then Groups.Add(Campus)
        If Not GithubReady Then Groups.Add(Github)
        Groups.Add(Rest)

        Dim Ordered As New List(Of String)
        Dim Seen As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
        For Each Group As List(Of String) In Groups
            For Each One As String In Group
                If Seen.Add(One) Then Ordered.Add(One)
            Next
        Next

        If CampusReady Then
            Logger.Info("整合包选源：校内源可达，优先内网")
        ElseIf GithubReady Then
            Logger.Info("整合包选源：校内不可达，GitHub 优选可用，改用 GitHub")
        Else
            Logger.Info("整合包选源：校内与 GitHub 均不可用，改用 CDN")
        End If
        Return Ordered
    End Function

End Module
