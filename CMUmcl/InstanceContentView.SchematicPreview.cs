// SPDX-License-Identifier: GPL-3.0-only
using System.IO;
using System.Windows;
using System.Windows.Controls;
using CMUmcl.Content;
using Microsoft.Win32;

namespace CMUmcl;

internal sealed partial class InstanceContentView
{
    private SchematicPreviewSession? _schematicPreview;
    private CancellationTokenSource? _previewCancellation;
    private string? _previewPack;
    private SchematicPreviewHost? _previewViewport;
    private CancellationTokenSource? _componentCancellation;
    internal Func<SchematicPreviewUpdateClient>? PreviewUpdatesFactory { get; set; }
    private void StopSchematicPreview()
    {
        _componentCancellation?.Cancel(); _componentCancellation = null;
        _previewCancellation?.Cancel(); _previewCancellation = null;
        _schematicPreview?.Dispose(); _schematicPreview = null;
        var viewport = _previewViewport; _previewViewport = null; viewport?.Dispose();
    }

    private Button PreviewBackButton() => _externalSchematic != null
        ? Button("关闭预览", () => BackRequested?.Invoke())
        : Button("← 返回原理图", () => { StopSchematicPreview(); _generation++; ShowSchematics(); _status.Text = ""; });

    private Button FileAssociationButton() => Button("设置默认打开方式", () =>
    {
        try
        {
            SchematicFileAssociation.Register();
            _status.Text = "已添加打开方式。请在 Windows 默认应用中为 .litematic 选择 CMUmcl 或 CMUmcl Portable。";
            SchematicFileAssociation.OpenDefaultApps();
        }
        catch (Exception ex)
        {
            _status.Text = "请右键投影文件，选择“打开方式”，在“选择其他应用”中选中 CMUmcl.exe 并设为默认。" + ex.Message;
        }
    });

    private void ExtensionInstalled(string message)
    {
        _status.Text = message;
        if (_externalSchematic != null) OpenSchematicPreview(_externalSchematic);
    }

    private void ShowSchematicExtension()
    {
        if(Closed)return; StopSchematicPreview(); int generation=++_generation;
        var lifetime=new CancellationTokenSource(); _componentCancellation=lifetime;
        var panel=new StackPanel();_body.Content=new ScrollViewer {Content=InstancePageUi.Card(panel),VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        panel.Children.Add(Label("可选原理图预览扩展",20));
        var hint = Label("安装扩展后可预览原理图。", 14);
        panel.Children.Add(hint);
        var details=Label("",14);panel.Children.Add(details);

        var buttons=new WrapPanel();panel.Children.Add(buttons);
        var resume = Button("返回预览", () => OpenSchematicPreview(_externalSchematic!));
        SchematicPreviewOffer? offer=null;bool busy=false;
        Button check=null!,install=null!;
        check=Button("检查在线版本",async()=>await Check());buttons.Children.Add(check);
        install=Button("安装扩展",async()=>await Install());install.IsEnabled=false;buttons.Children.Add(install);
        var cancel=Button("取消",()=>lifetime.Cancel());buttons.Children.Add(cancel);
        buttons.Children.Add(Button("从本地安装",InstallSchematicPreview));
        resume.Visibility = Visibility.Collapsed;
        buttons.Children.Add(resume);
        buttons.Children.Add(PreviewBackButton());
        panel.Children.Add(Label("将单个 .litematic 文件拖入启动器即可预览。要双击打开，请在 Windows 默认应用中选择 CMUmcl。", 13));
        panel.Children.Add(FileAssociationButton());
        bool Current()=>!Closed && _generation==generation;
        void State() {
            string? version=null;try{version=SchematicPreviewSession.InstalledVersion();}catch(Exception ex){install.IsEnabled=false;details.Text="扩展状态需要修复："+ex.Message;_status.Text="扩展目录不可用，暂时无法安装。";return;}
            details.Text=version==null?"尚未安装预览扩展":"当前扩展版本："+version;
            if (_externalSchematic != null)
            {
                string file = Path.GetFileName(_externalSchematic);
                hint.Text = version == null ? $"安装完成后将自动预览「{file}」。" : $"当前投影：{file}";
                resume.Visibility = version == null ? Visibility.Collapsed : Visibility.Visible;
            }
            if(offer!=null) {
                details.Text+=$"\n在线版本：{offer.Release.Version} · {offer.Release.Size/1048576.0:F2} MiB\n{offer.Release.Notes}";
                bool newer=version==null || CMUmcl.Update.UpdateProtocol.ParseVersion(offer.Release.Version)>CMUmcl.Update.UpdateProtocol.ParseVersion(version);
                install.Content=version==null?"安装扩展":"更新扩展"; install.IsEnabled=newer && !busy && !lifetime.IsCancellationRequested;
                if(!newer)details.Text+="\n已是最新版本。";
            }
        }
        async Task Check() {
            if(busy||lifetime.IsCancellationRequested)return;busy=true;check.IsEnabled=false;install.IsEnabled=false;_status.Text="正在检查更新…";
            try{using var client=PreviewUpdatesFactory?.Invoke()??new SchematicPreviewUpdateClient();var result=await client.CheckAsync(lifetime.Token);if(Current()){offer=result;_status.Text="版本信息已更新。";}}
            catch(OperationCanceledException){if(Current())_status.Text="已取消扩展操作。";}
            catch(Exception ex){if(Current())_status.Text="检查扩展失败："+ex.Message;}
            finally{busy=false;if(Current()){check.IsEnabled=!lifetime.IsCancellationRequested;State();}}
        }
        async Task Install() {
            if(busy||offer==null||lifetime.IsCancellationRequested)return;
            var selected=offer;
            busy=true;check.IsEnabled=false;install.IsEnabled=false;
            try{
                if(!await _confirm("安装可选预览扩展",$"即将从 csumcl.mcapcs.cn 下载扩展 {selected.Release.Version}，大小 {selected.Release.Size/1048576.0:F2} MiB。确认继续？")||!Current()||lifetime.IsCancellationRequested)return;
                using var client=PreviewUpdatesFactory?.Invoke()??new SchematicPreviewUpdateClient();
                await client.InstallAsync(selected,lifetime.Token,new Progress<string>(message=>{if(Current())_status.Text=message;}));
                if(Current()) ExtensionInstalled("扩展已安装。");
            }
            catch(OperationCanceledException){if(Current())_status.Text="已取消，原有扩展保持可用。";}
            catch(Exception ex){if(Current())_status.Text="扩展安装失败，原有版本已保留："+ex.Message;}
            finally{busy=false;if(Current()){check.IsEnabled=!lifetime.IsCancellationRequested;State();}}
        }
        State();_ = Check();
    }

    private async void InstallSchematicPreview()
    {
        int generation = _generation;
        var dialog = new OpenFileDialog { Title = "选择本地构建扩展的 component.json", Filter = "预览扩展清单 (component.json)|component.json" };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        if (Closed || !await _confirm("安装本地预览扩展", "本地扩展未经发布者签名验证，请确认来源可信后安装。") ||
            Closed || generation != _generation) return;
        try
        {
            StopSchematicPreview();
            await Task.Run(() => SchematicPreviewSession.InstallLocal(dialog.FileName));
            if (!Closed && generation == _generation) ExtensionInstalled("本地扩展已安装。");
        }
        catch (Exception ex) { if (!Closed && generation == _generation) _status.Text = "扩展安装失败：" + ex.Message; }
    }

    internal async void OpenSchematicPreview(string path)
    {
        if (Closed) return;
        if (_externalSchematic != null && path != _externalSchematic) return;
        try { path = _files.Folder(path); }
        catch (Exception ex) { _status.Text = "无法读取投影：" + ex.Message; return; }
        bool stack;
        try { SchematicPreviewSession.ResolveInstalled(); stack = SchematicPreviewMaterials.SupportsStack; }
        catch (Exception ex) { ShowSchematicExtension(); _status.Text = ex.Message; return; }
        if (!stack && (_previewPack == null || !File.Exists(_previewPack)))
        {
            var dialog = new OpenFileDialog { Title = "选择本地 Minecraft Java 完整资源包（扩展不附带材质）", Filter = "Minecraft Java 资源包 (*.zip)|*.zip" };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true || Closed)
            {
                if (!Closed && _externalSchematic != null && _body.Content == null) BackRequested?.Invoke();
                return;
            }
            _previewPack = dialog.FileName;
        }
        StopSchematicPreview();
        int generation = ++_generation;
        var cancellation = new CancellationTokenSource(); _previewCancellation = cancellation;
        var panel = new Grid(); panel.RowDefinitions.Add(new() { Height = GridLength.Auto }); panel.RowDefinitions.Add(new() { Height = GridLength.Auto }); panel.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        _body.Content = panel;
        panel.Children.Add(Label(Path.GetFileName(path), 18));
        var actions = new WrapPanel(); Grid.SetRow(actions, 1); panel.Children.Add(actions);
        actions.Children.Add(PreviewBackButton());
        actions.Children.Add(stack?Button("材质包",()=>ShowSchematicMaterials(path)):Button("更换资源包", () => { _previewPack = null; OpenSchematicPreview(path); }));
        if (_externalSchematic != null) actions.Children.Add(FileAssociationButton());
        // Keep all controls in the same wrap panel so narrow viewports can wrap per button.
        int firstCameraButton = actions.Children.Count;
        var viewport = new SchematicPreviewHost { Margin = new Thickness(4) }; _previewViewport = viewport;
        Grid.SetRow(viewport, 2); panel.Children.Add(viewport);
        viewport.SurfaceDestroyed += () => {
            cancellation.Cancel();
            if (ReferenceEquals(_previewViewport, viewport)) { _schematicPreview?.Dispose(); _schematicPreview = null; }
        };
        async Task Send(object command)
        {
            var session = _schematicPreview;
            if (session == null || cancellation.IsCancellationRequested) return;
            try { await session.CommandAsync(command, cancellation.Token); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!Closed && generation == _generation) { EnableCamera(false); _status.Text = "预览已停止：" + ex.Message; StopSchematicPreview(); } }
        }
        bool resizing = false, resizeAgain = false;
        async void Resize()
        {
            resizeAgain = true;
            if (resizing || _schematicPreview == null || cancellation.IsCancellationRequested) return;
            resizing = true;
            try { while (resizeAgain && !cancellation.IsCancellationRequested) { resizeAgain = false; await Send(new { command = "resize" }); } }
            finally { resizing = false; }
        }
        viewport.BoundsChanged += Resize;
        var flight = Button("自由视角 (V)", async () =>
        {
            if (_schematicPreview is { SupportsSpectator: true } current)
                await Send(new { command = "spectator", enabled = !current.Spectator });
        });
        flight.Visibility = Visibility.Collapsed;
        actions.Children.Add(flight);
        actions.Children.Add(Button("左转", async () => await Send(new { command = "orbit", x = -90, y = 0 })));
        actions.Children.Add(Button("右转", async () => await Send(new { command = "orbit", x = 90, y = 0 })));
        var closer = Button("放大", async () => await Send(new { command = "zoom", factor = 0.8 }));
        var farther = Button("缩小", async () => await Send(new { command = "zoom", factor = 1.25 }));
        actions.Children.Add(closer);
        actions.Children.Add(farther);
        actions.Children.Add(Button("重置视角", async () => await Send(new { command = "fit" })));
        void EnableCamera(bool enabled)
        {
            for (int i = firstCameraButton; i < actions.Children.Count; i++)
                actions.Children[i].IsEnabled = enabled;
        }
        EnableCamera(false);
        _status.Text = "正在加载预览…";
        try
        {
            IntPtr parent = await viewport.WaitForHandleAsync(cancellation.Token);
            var packs=stack?await Task.Run(()=>SchematicPreviewMaterials.Enabled(),cancellation.Token):null;
            VanillaPack? vanilla = null;
            Task<VanillaSync>? sync = null;
            if (stack)
            {
                sync = SchematicVanillaMaterials.Shared.SyncAsync();
                vanilla = await Task.Run(SchematicVanillaMaterials.ReadCache, cancellation.Token);
                if (vanilla == null && !sync.IsCompleted)
                {
                    cancellation.Token.ThrowIfCancellationRequested();
                    _status.Text = "正在准备正式版材质，首次可能需要下载游戏资源…";
                    await Task.WhenAny(sync, Task.Delay(TimeSpan.FromSeconds(12), cancellation.Token));
                }
                cancellation.Token.ThrowIfCancellationRequested();
                if (sync.IsCompleted) vanilla = (await sync).Pack;
                _status.Text = "正在加载预览…";
            }
            var session = await SchematicPreviewSession.OpenAsync(path, stack?"":_previewPack!, parent, cancellation.Token,packs:packs,vanilla:vanilla);
            if (Closed || generation != _generation || cancellation.IsCancellationRequested) { session.Dispose(); return; }
            _schematicPreview = session;
            session.Failed += message => Dispatcher.BeginInvoke(new Action(() => {
                if (!Closed && generation == _generation && !cancellation.IsCancellationRequested) {
                    EnableCamera(false); _status.Text = "预览已停止：" + message; StopSchematicPreview();
                }
            }));
            string baseLabel = session.VanillaVersion is { } id ? "Java " + id : "内置基础材质";
            string summary = session.Summary + (stack ? $" · {baseLabel} + {packs!.Count} 个自定义包" : "");
            void UpdateNavigation()
            {
                if (Closed || cancellation.IsCancellationRequested || !ReferenceEquals(session, _schematicPreview)) return;
                bool flying = session.Spectator;
                flight.Content = flying ? "退出自由视角 (Esc)" : "自由视角 (V)";
                closer.Content = flying ? "向前靠近" : "放大";
                farther.Content = flying ? "向后退远" : "缩小";
                _status.Text = flying
                    ? $"自由视角 · {session.FlightSpeed:0.##} 格/秒 · 拖动转向 · WASD 移动 · 空格上升 · Ctrl 下降 · Shift 加速 · 滚轮调速 · R 重置"
                    : summary + (session.SupportsSpectator
                        ? " · 左键旋转 · 右键平移 · 滚轮缩放 · V 自由视角"
                        : " · 拖动旋转 · Shift 拖动平移 · 滚轮缩放");
            }
            if (session.SupportsSpectator)
            {
                flight.Visibility = Visibility.Visible;
                session.NavigationChanged += () => Dispatcher.BeginInvoke(new Action(UpdateNavigation));
            }
            EnableCamera(true);
            UpdateNavigation();
            Resize();
            if (sync != null && (await sync).Pack is { } latest && latest.Version != session.VanillaVersion)
            {
                summary += vanilla?.Version == latest.Version
                    ? " · 未应用正式版材质，请检查扩展版本"
                    : $" · {latest.Version} 已同步，重新打开预览生效";
                UpdateNavigation();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!Closed && generation == _generation) { _status.Text = "预览失败：" + ex.Message; StopSchematicPreview(); } }
    }
}
