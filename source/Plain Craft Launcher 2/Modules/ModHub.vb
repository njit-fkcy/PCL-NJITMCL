Imports System.IO
Imports System.Net.Security
Imports System.Net.Sockets
Imports System.Text
Imports System.Threading

''' <summary>
''' 启动器与社团官网中控（njit-hub）的长连接：TCP 24443/TLS，按行 JSON 协议。
''' 登录后建立连接，服务端把未读徽章、私信与会话变化实时推下来；断线自动重连（指数退避）。
''' 连接断开或未建立时，徽章与消息页仍回退到原来的 HTTP 轮询，保证功能不丢。
''' </summary>
Public Module ModHub

    ''' <summary>中控长连接默认端口（TLS，证书为官网域名证书）。</summary>
    Public Const DefaultPort As Integer = 24443

    ''' <summary>中控地址：默认取官网域名，可用环境变量 NJITMCL_HUB_ADDR（host:port）覆盖（测试用）。</summary>
    Public ReadOnly Property HubHost As String
        Get
            Dim OverrideAddr As String = Environment.GetEnvironmentVariable("NJITMCL_HUB_ADDR")
            If Not String.IsNullOrWhiteSpace(OverrideAddr) Then
                Return OverrideAddr.Trim().Split(":"c)(0)
            End If
            Try
                Return New Uri(ModNJIT.ClubHomepage).Host
            Catch
                Return "www.njit-fkcy.top"
            End Try
        End Get
    End Property

    ''' <summary>中控长连接端口，默认 24443。</summary>
    Public ReadOnly Property HubPort As Integer
        Get
            Dim OverrideAddr As String = Environment.GetEnvironmentVariable("NJITMCL_HUB_ADDR")
            If Not String.IsNullOrWhiteSpace(OverrideAddr) Then
                Dim Parts() As String = OverrideAddr.Trim().Split(":"c)
                Dim Parsed As Integer
                If Parts.Length >= 2 AndAlso Integer.TryParse(Parts(1), Parsed) AndAlso Parsed > 0 AndAlso Parsed < 65536 Then
                    Return Parsed
                End If
            End If
            Return DefaultPort
        End Get
    End Property

    Private ReadOnly StateLock As New Object()
    Private Generation As Integer = 0
    Private AuthFailedGen As Integer = -1
    Private Client As TcpClient
    Private Stream As SslStream
    Private ActiveToken As String = ""
    Private ConnectedFlag As Boolean = False

    ''' <summary>长连接已建立（收到 welcome）。在后台线程触发。</summary>
    Public Event Connected()

    ''' <summary>收到中控 social 频道事件。在后台线程触发。</summary>
    Public Event SocialEvent(EventName As String, Payload As JObject)

    ''' <summary>中控判定设备令牌无效（已停止重连）。在后台线程触发。</summary>
    Public Event AuthFailed()

    ''' <summary>当前是否已与中控建立长连接。</summary>
    Public ReadOnly Property IsConnected As Boolean
        Get
            SyncLock StateLock
                Return ConnectedFlag
            End SyncLock
        End Get
    End Property

    ''' <summary>登录后确保长连接已启动；未登录或同一令牌仍在运行时不重复启动。</summary>
    Public Sub EnsureStarted()
        Dim Token As String = ModSocial.DeviceToken
        If String.IsNullOrWhiteSpace(Token) Then Return
        SyncLock StateLock
            If ConnectedFlag OrElse (AuthFailedGen < 0 AndAlso ActiveToken = Token AndAlso Generation > 0 AndAlso WorkerAlive) Then Return
        End SyncLock
        Restart()
    End Sub

    Private WorkerAlive As Boolean = False

    ''' <summary>按当前设备令牌重建长连接（登录、切换账号后调用）。</summary>
    Public Sub Restart()
        Dim Token As String = ModSocial.DeviceToken
        Dim OldClient As TcpClient = Nothing
        Dim OldStream As SslStream = Nothing
        Dim NewGen As Integer = 0
        SyncLock StateLock
            Generation += 1
            NewGen = Generation
            AuthFailedGen = -1
            ConnectedFlag = False
            ActiveToken = If(Token, "")
            OldClient = Client
            OldStream = Stream
            Client = Nothing
            Stream = Nothing
            If String.IsNullOrWhiteSpace(Token) Then
                WorkerAlive = False
                NewGen = 0
            Else
                WorkerAlive = True
                Dim Worker As New Thread(Sub() RunLoop(NewGen, Token)) With {
                    .IsBackground = True, .Name = "SocialHub"}
                Worker.Start()
            End If
        End SyncLock
        '旧连接在锁外关闭，避免卡住调用线程
        If OldStream IsNot Nothing Then
            Try
                OldStream.Close()
            Catch
            End Try
        End If
        If OldClient IsNot Nothing Then
            Try
                OldClient.Close()
            Catch
            End Try
        End If
    End Sub

    ''' <summary>停止长连接（退出登录、退出程序时调用）。</summary>
    Public Sub Shutdown()
        Dim OldClient As TcpClient = Nothing
        Dim OldStream As SslStream = Nothing
        SyncLock StateLock
            Generation += 1
            AuthFailedGen = -1
            ConnectedFlag = False
            ActiveToken = ""
            WorkerAlive = False
            OldClient = Client
            OldStream = Stream
            Client = Nothing
            Stream = Nothing
        End SyncLock
        If OldStream IsNot Nothing Then
            Try
                OldStream.Close()
            Catch
            End Try
        End If
        If OldClient IsNot Nothing Then
            Try
                OldClient.Close()
            Catch
            End Try
        End If
    End Sub

    Private Function IsCurrent(Gen As Integer) As Boolean
        SyncLock StateLock
            Return Gen = Generation AndAlso AuthFailedGen <> Gen
        End SyncLock
    End Function

    ''' <summary>连接循环：连接 → TLS 握手 → hello/welcome → 读取事件 → 断线指数退避重连。</summary>
    Private Sub RunLoop(Gen As Integer, Token As String)
        Dim Backoff As Integer = 2000
        Do
            If Not IsCurrent(Gen) Then Exit Do
            Dim Tcp As New TcpClient()
            Dim Ssl As SslStream = Nothing
            Try
                Dim Connecting As System.Threading.Tasks.Task = Tcp.ConnectAsync(HubHost, HubPort)
                If Not Connecting.Wait(10000) Then Throw New TimeoutException("连接超时")
                If Not IsCurrent(Gen) Then Exit Try
                Ssl = New SslStream(Tcp.GetStream(), False)
                Ssl.AuthenticateAsClient(HubHost)
                Dim Stale As Boolean = False
                SyncLock StateLock
                    If Gen <> Generation Then
                        Stale = True
                    Else
                        Client = Tcp
                        Stream = Ssl
                    End If
                End SyncLock
                If Stale Then Exit Try
                Dim Writer As New StreamWriter(Ssl, New UTF8Encoding(False)) With {
                    .AutoFlush = True, .NewLine = vbLf}
                Dim Reader As New StreamReader(Ssl, Encoding.UTF8)
                SendLine(Writer, New JObject(
                    New JProperty("v", 1),
                    New JProperty("type", "hello"),
                    New JProperty("role", "launcher"),
                    New JProperty("deviceToken", Token),
                    New JProperty("topics", New JArray("badge", "messages")),
                    New JProperty("agent", "NJITMCL/" & VersionBaseName)))
                '服务端每 25 秒发一次 ping；75 秒收不到任何数据视为连接已死，触发重连
                Ssl.ReadTimeout = 75000
                Backoff = 2000
                While IsCurrent(Gen)
                    Dim Line As String = Reader.ReadLine()
                    If Line Is Nothing Then Exit While
                    If String.IsNullOrWhiteSpace(Line) Then Continue While
                    Dim Msg As JObject
                    Try
                        Msg = TryCast(JObject.Parse(Line), JObject)
                    Catch
                        Continue While
                    End Try
                    If Msg IsNot Nothing Then HandleMessage(Msg, Writer, Gen)
                End While
            Catch ex As Exception
                If IsCurrent(Gen) Then Logger.Warn(ex, "中控长连接断开")
            Finally
                SyncLock StateLock
                    If Gen = Generation Then
                        ConnectedFlag = False
                        If Client Is Tcp Then Client = Nothing
                        If Stream Is Ssl Then Stream = Nothing
                    End If
                End SyncLock
                If Ssl IsNot Nothing Then
                    Try
                        Ssl.Close()
                    Catch
                    End Try
                End If
                Try
                    Tcp.Close()
                Catch
                End Try
            End Try
            If Not IsCurrent(Gen) Then Exit Do
            '指数退避重连：2s → 4s → 8s → 16s → 30s 封顶
            Dim Waited As Integer = 0
            While Waited < Backoff AndAlso IsCurrent(Gen)
                Thread.Sleep(500)
                Waited += 500
            End While
            Backoff = Math.Min(Backoff * 2, 30000)
        Loop
        SyncLock StateLock
            If Gen = Generation Then WorkerAlive = False
        End SyncLock
    End Sub

    Private Sub HandleMessage(Msg As JObject, Writer As StreamWriter, Gen As Integer)
        '旧连接在新一代连接建立后收到的残留消息直接丢弃，避免重复事件
        If Not IsCurrent(Gen) Then Return
        Dim MsgType As String = If(Msg("type")?.ToString(), "")
        Select Case MsgType
            Case "welcome"
                SyncLock StateLock
                    If Gen = Generation Then ConnectedFlag = True
                End SyncLock
                Logger.Info("中控长连接已建立：" & HubHost & ":" & HubPort)
                RaiseConnectedSafe()
            Case "ping"
                SendLine(Writer, New JObject(
                    New JProperty("v", 1),
                    New JProperty("type", "pong"),
                    New JProperty("ts", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())))
            Case "pong"
                '心跳应答，无需处理
            Case "channel"
                If String.Equals(Msg("channel")?.ToString(), "social", StringComparison.OrdinalIgnoreCase) AndAlso
                   String.Equals(Msg("action")?.ToString(), "event", StringComparison.OrdinalIgnoreCase) Then
                    Dim EventName As String = If(Msg("event")?.ToString(), "")
                    If EventName <> "" Then
                        RaiseSocialEventSafe(EventName, TryCast(Msg("payload"), JObject))
                    End If
                End If
            Case "error"
                Dim Code As String = If(Msg("code")?.ToString(), "")
                Dim Detail As String = If(Msg("message")?.ToString(), "")
                Logger.Warn("中控长连接返回错误：" & Code & " " & Detail)
                If Code = "auth_failed" Then
                    '设备令牌已失效：停止重连，交给 HTTP 接口统一触发会话撤销
                    SyncLock StateLock
                        If Gen = Generation Then
                            ConnectedFlag = False
                            AuthFailedGen = Gen
                        End If
                    End SyncLock
                    RaiseAuthFailedSafe()
                End If
        End Select
    End Sub

    '事件在后台线程触发：订阅方异常不能打断长连接读取循环
    Private Sub RaiseConnectedSafe()
        Try
            RaiseEvent Connected()
        Catch ex As Exception
            Logger.Warn(ex, "处理中控连接事件失败")
        End Try
    End Sub

    Private Sub RaiseSocialEventSafe(EventName As String, Payload As JObject)
        Try
            RaiseEvent SocialEvent(EventName, Payload)
        Catch ex As Exception
            Logger.Warn(ex, "处理中控推送事件失败：" & EventName)
        End Try
    End Sub

    Private Sub RaiseAuthFailedSafe()
        Try
            RaiseEvent AuthFailed()
        Catch ex As Exception
            Logger.Warn(ex, "处理中控鉴权失败事件失败")
        End Try
    End Sub

    Private Sub SendLine(Writer As StreamWriter, Obj As JObject)
        If Writer Is Nothing OrElse Obj Is Nothing Then Return
        Try
            Writer.WriteLine(Obj.ToString(Newtonsoft.Json.Formatting.None))
        Catch ex As Exception
            Logger.Warn(ex, "中控长连接发送失败")
        End Try
    End Sub

End Module
