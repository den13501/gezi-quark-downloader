// GeZi —— 多网盘下载器 (Multi-cloud downloader)
// Copyright (C) 2026  Yi Yuan
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU Affero General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU Affero General Public License for more details.
// You should have received a copy of the GNU Affero General Public License
// along with this program.  If not, see <https://www.gnu.org/licenses/agpl-3.0>.

// ---- 本文件是 MainWindow 的 partial 之一（代码规范化拆分，2026-10-24） ----
// 成员按功能归组，全部成员声明在同一 partial 类里，作用域与拆分前完全一致。
// 职责：设置读写、启动项、代理

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;   // ToggleButton（续传列表的真复选框）
using System.Windows.Data;                  // Binding（同上）
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;   // RenderTargetBitmap（主题切换的双快照）
using System.Windows.Threading;
using GeZi.Core.Api;
using GeZi.DownloadEngine;
using GeZi.Core.Models;
using GeZi.Core.Support;
using GeZi.DownloadEngine.Storage;
using GeZi.Services;
using System.Text.RegularExpressions;
using Button = System.Windows.Controls.Button;
using Orientation = System.Windows.Controls.Orientation;
using SelectionMode = System.Windows.Controls.SelectionMode;
using MessageBox = System.Windows.MessageBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Run = System.Windows.Documents.Run;
using TextTrimming = System.Windows.TextTrimming;
using DiagClock = System.Diagnostics.Stopwatch;
using GeZi.Providers;
using GeZi.Providers.Quark;
using GeZi.Providers.Uc;
using GeZi.Providers.Aliyun;
using GeZi.Providers.Xunlei;
using GeZi.Providers.Shared;
using GeZi.Providers.Qr;
using ShapePath = System.Windows.Shapes.Path;   // 避免与 System.IO.Path 撞名

namespace GeZi
{
    public partial class MainWindow : Window
    {

        // ---------------- 窗口圆角 ----------------
        // WPF 自己没法给顶层窗口加圆角（除非开 AllowsTransparency，那会关掉硬件加速、
        // 影响最大化行为，对一个持续刷新的下载界面不划算）。
        // Windows 11 的 DWM 提供了原生圆角，一次调用即可，且由系统裁剪内容、不留锯齿。

        /// <summary>
        /// 给窗口加系统级圆角（实现在 <see cref="DialogChrome.ApplyRoundedCorners"/>，
        /// 小窗共用同一份）。Win11 生效；Win10 上静默忽略 —— 圆角只是观感，
        /// 不该因为它让程序出问题，也**不写日志**（成功是常态，写进日志只是噪音）。
        /// </summary>
        private void ApplyWindowRoundedCorners()
        {
            DialogChrome.ApplyRoundedCorners(this);
        }


        /// <summary>
        /// 设置页「跟随系统代理」开关（2026-10-11 新增）。
        /// 走独立处理器而不是 <see cref="OnSettingChanged"/>（同 <see cref="OnClipboardAutoParseChanged"/>
        /// 的理由）：这个开关只写一个核心层静态标志，不需要重建下载调度器 ——
        /// 为它重建调度器反而会打断在途任务。
        /// ⚠️ 静态开关只影响**此后新建**的连接：已发起的请求不会改道，
        ///    所以日志里要跟用户讲清楚"重新开始下载 / 重新登录后生效"。
        /// </summary>
        /// <summary>
        /// 链接池换链加速开关（2026-12-05）。
        /// <para>
        /// 只改 <c>AltLinks</c>（3 = 开 / 1 = 关），**不动** <c>LinkRefresher</c> ——
        /// 直链失效时的自动换链是另一条路，关闭链接池后照样工作。
        /// </para>
        /// <para>
        /// 🚨 必须清零 <c>_altLinksUnavailable</c>：它在一次会话里「拿不到多链就永久放弃」，
        /// 用户重新打开开关时要给它一次重新尝试的机会。
        /// </para>
        /// </summary>
        private void OnLinkPoolChanged(object sender, RoutedEventArgs e)
        {
            if (_applyingSettings) return;
            try
            {
                bool on = LinkPoolOnRadio.IsChecked == true;
                _settings.AltLinks = on ? 3 : 1;
                _settings.LinkPoolConfigured = true;
                _altLinksUnavailable = false;
                SettingsStore.Save(_settings);
                Log(on
                    ? UiText.Get("String.Code.MainWindow.Settings.54d9c5cafe")
                    : UiText.Get("String.Code.MainWindow.Settings.3f32ed6e31"));
            }
            catch (Exception ex)
            {
                Log(UiText.Get("String.Code.MainWindow.Settings.0612086345") + ex.Message);
            }
        }


        private void OnUseSystemProxyChanged(object sender, RoutedEventArgs e)
        {
            if (_applyingSettings) return;
            try
            {
                bool on = UseSystemProxyCheck.IsChecked == true;
                _settings.UseSystemProxy = on;
                SettingsStore.Save(_settings);
                NetworkOptions.UseSystemProxy = on;
                Log(on
                    ? UiText.Get("String.Code.MainWindow.Settings.ad3268d2fe")
                    : UiText.Get("String.Code.MainWindow.Settings.0f9c2a8e9d"));
            }
            catch (Exception ex)
            {
                Log(UiText.Get("String.Code.MainWindow.Settings.3224d1c4ef") + ex.Message);
            }
        }


        /// <summary>
        /// 滑到底部时继续加载：缓冲里还有没露的直接露，取完了才去要下一页。
        /// </summary>
        private async void LoadMoreItems()
        {
            if (_dirLoadingMore || _curDir == null) return;

            if (_files.Count < _curDir.Items.Count)
            {
                RevealNextBatch();
                UpdateDirMoreHint();
                return;
            }
            if (!_curDir.HasMore) return;      // 真到底了

            _dirLoadingMore = true;
            int token = _dirLoadToken;
            string fid = _curFid;
            try
            {
                var page = await FetchDirPageAsync(fid, _curDir.NextPage);
                if (token != _dirLoadToken) return;   // 期间又切了目录 → 作废
                _curDir.Items.AddRange(SortDirEntries(page.Items));
                _curDir.NextPage++;
                _curDir.HasMore = page.HasMore;
                RevealNextBatch();
                LogDetail(UiText.Get("String.Code.MainWindow.Settings.fc77498389") + page.Items.Count + UiText.Get("String.Code.MainWindow.Settings.d7b7d481a7")
                    + _curDir.Items.Count + UiText.Get("String.Code.MainWindow.Settings.86e81f2ffb"));
            }
            catch (Exception ex)
            {
                Log(UiText.Get("String.Code.MainWindow.Settings.ea1aefbc51") + ex.Message);
            }
            finally
            {
                _dirLoadingMore = false;
                UpdateDirMoreHint();
            }
        }


        private async Task<List<DownloadItem>> NoSaveGetItemsAsync(List<ShareFileItem> files,
            CancellationToken ct = default(CancellationToken))
        {
            ct.ThrowIfCancellationRequested();
            // 重解析分享所需的上下文。
            // ⚠️ 必须在**任何 await 之前**取快照：下载准备期间用户可能双击进别的目录，
            // _pathList 会变（提取码同理，下载器回调更不能回头读 PassBox）。
            string shareDir = CurrentShareRelDir();
            string passcode = _share.Passcode;
            string startFid = _share.StartFid;
            var targets = files.Select(f => new LinkTarget { Fid = f.Fid, Token = f.Token, Name = f.Name }).ToList();
            var urlOf = await FetchUrlsWithRetryAsync(targets, fromShare: true, ct: ct);
            var items = new List<DownloadItem>();
            foreach (var f in files)
            {
                DownloadLink link;
                if (urlOf.TryGetValue(f.Fid, out link))
                {
                    var item = new DownloadItem
                    {
                        Name = f.Name, Size = f.Size, Url = link.DownloadUrl, RelDir = f.RelDir,
                        Md5 = link.Md5, Sha1 = link.Sha1, Sha256 = link.Sha256,
                        Fid = f.Fid, Token = f.Token, FromShare = true,
                        // 🚨 2026-11-03：把原始分享链接与转存 fid 也带上，
                        //   续传记录靠它们实现「百分百可恢复」。
                        ShareUrl = _share.ShareUrl,
                        SavedFid = link.StoredId,
                        // f.RelDir 是「相对当前浏览目录」的，拼上 shareDir 才是「相对分享进入点」的完整路径
                        Passcode = passcode, StartFid = startFid,
                        ShareRelDir = Path.Combine(shareDir, f.RelDir ?? ""),
                        StoredKind = _share.Kind,
                        // 🚨 2026-11-22：分享上下文跟着任务走，换链不再读全局 _share.PwdId/_share.Stoken
                        PwdId = _share.PwdId, Stoken = _share.Stoken,
                        PanKind = _share.Kind,
                        AccountKey = ComputeAccountTag((int)_share.Kind),
                    };
                    // 阿里/迅雷分享取链会先转存一份，这个 id 要留到任务结束再删。
                    // ⚠️ 必须走 NoteStored：它同时落盘，崩溃后下次启动能补删。
                    NoteStored(item, _share.Kind, link.StoredId);
                    items.Add(item);
                }
                else
                    LogDetail(UiText.Get("String.Code.MainWindow.Settings.1d4dbe86f1") + f.Name);
            }
            return items;
        }


        private async Task<List<DownloadItem>> SaveAndGetItemsAsync(List<ShareFileItem> files,
            CancellationToken ct = default(CancellationToken))
        {
            var items = new List<DownloadItem>();
            ct.ThrowIfCancellationRequested();

            // 🚨 转存用的客户端必须是**当前分享那一家**（夸克 / UC），不能用 _panAccount.Client。
            //    用户实测：登录着迅雷时下 UC 分享，_panAccount.Client 是 null → 整批失败。
            QuarkClient transit = TransitClient;
            if (transit == null)
            {
                Log(UiText.Get("String.Code.MainWindow.Settings.21eb2720af"));
                return await NoSaveGetItemsAsync(files, ct);
            }

            string toFid = await EnsureFolderAsync(QuarkConstants.DefaultFolder);
            if (string.IsNullOrEmpty(toFid))
            {
                Log(UiText.Get("String.Code.MainWindow.Settings.f4eee5ebb3"));
                return items;
            }

            // 转存失败（非容量类）的批次，循环结束后统一走免转存兜底。
            var failedBatches = new List<List<ShareFileItem>>();

            for (int i = 0; i < files.Count; i += 50)
            {
                ct.ThrowIfCancellationRequested();   // 每批转存前查一次 → 终止不必等整批跑完
                var batch = files.Skip(i).Take(50).ToList();
                var fids = batch.Select(f => f.Fid).ToList();
                var tokens = batch.Select(f => f.Token).ToList();
                List<string> newFids;
                try
                {
                    newFids = await transit.SaveShareAndGetFidsAsync(fids, tokens, toFid, _share.PwdId, _share.Stoken, ct);
                }
                catch (OperationCanceledException)
                {
                    throw;   // 终止入队：原样上抛（否则会被下面的 catch 吞成"转存失败"继续跑）
                }
                catch (QuarkApiException ex) when (QuarkClient.IsCapacityMessage(ex.Message))
                {
                    // 容量不足：不用"continue 跳过这批"，而是整批降级 ——
                    // 容量满时后续每批都会失败，继续试只是浪费时间与请求额度。
                    throw new CapacityDowngradeException();
                }
                catch (Exception ex)
                {
                    // 2026-12-05：不再「整批跳过」—— 把这批记下来，循环结束后走免转存兜底。
                    // 原来转到一半失败（接口抖动、同名冲突、额度）这一批 50 个文件就没了，
                    // 而夸克/UC 分享本来就有免转存直链，用户完全不必重来。
                    Log(UiText.Get("String.Code.MainWindow.Settings.046f027cb9") + ex.Message);
                    failedBatches.Add(batch);
                    continue;
                }

                if (newFids.Count > 0)
                {
                    // 🚨 转存**一旦成功就立刻登记待清理** —— 不能像原来那样等到本批循环
                    // 末尾再加：中途若被「终止入队」打断（下面的 ThrowIfCancellationRequested
                    // 或取链抛取消），就会漏登记，网盘里留下**孤儿中转文件**。
                    // （这类"删除漏登记"是本项目栽过的坑，宁可提前登记。）
                    lock (_cleanupLock)
                        _pendingCleanupFids.AddRange(newFids);

                    ct.ThrowIfCancellationRequested();

                    // 懒校验（2026-10-24 修「点下载要等 5~6 秒」）。
                    // 转存接口返回的 save_as_top_fids 就是转存后的新 fid，可以直接取链。
                    // 原实现先 ListDirAsync 校验一遍，但列表排序是 file_type:asc（文件夹优先），
                    // 中转文件夹里旧文件夹一多，刚转存的文件就排不进前 50 条 -> 永远命中不了
                    // -> 白跑满 6 轮（0+1+1.5+2+2.5+3 = 10 秒）。改成只在取链失败时才回头校验。
                    var targets = new List<LinkTarget>();
                    for (int j = 0; j < newFids.Count; j++)
                    {
                        targets.Add(new LinkTarget
                        {
                            Fid = newFids[j],
                            Name = j < batch.Count ? batch[j].Name : newFids[j],
                        });
                    }
                    // 🚨 transit: true —— 这些 fid 在「转存用的中转文件夹」里，
                    //    归属**当前分享那一家**（夸克或 UC）的账号，必须用 TransitClient 取链。
                    //    用 _panAccount.Client 会在「登录迅雷、下 UC 分享」时拿错客户端 → 取链全失败。
                    var urlOf = await FetchUrlsWithRetryAsync(targets, fromShare: false, ct: ct, transit: true);

                    if (urlOf.Count == 0)
                    {
                        // 一个都没取到 -> 可能是转存没真正落盘，这时才做 ListDir 校验
                        ct.ThrowIfCancellationRequested();
                        newFids = await ResolveSavedFidsAsync(toFid, newFids);
                        if (newFids.Count == 0)
                        {
                            LogDetail(UiText.Get("String.Code.MainWindow.Settings.446e20a272"));
                            continue;
                        }
                        targets = new List<LinkTarget>();
                        for (int j = 0; j < newFids.Count; j++)
                        {
                            targets.Add(new LinkTarget
                            {
                                Fid = newFids[j],
                                Name = j < batch.Count ? batch[j].Name : newFids[j],
                            });
                        }
                        urlOf = await FetchUrlsWithRetryAsync(targets, fromShare: false, ct: ct, transit: true);
                    }

                    for (int j = 0; j < newFids.Count && j < batch.Count; j++)
                    {
                        DownloadLink link;
                        if (urlOf.TryGetValue(newFids[j], out link))
                            items.Add(new DownloadItem
                            {
                                Name = batch[j].Name, Size = batch[j].Size, Url = link.DownloadUrl, RelDir = batch[j].RelDir,
                                Md5 = link.Md5, Sha1 = link.Sha1, Sha256 = link.Sha256,
                                // 转存后要按"新 fid"取链，所以这里记的是转存后的 fid，不是分享里的
                                Fid = newFids[j], FromShare = false,
                                // 🚨 2026-11-03：原始链接 + 转存后 fid 都带上（续传兜底）
                                ShareUrl = _share.ShareUrl,
                                SavedFid = newFids[j],
                                // 🚨 2026-11-22：转存后仍是"这家网盘"的任务，换链要用对客户端
                                PanKind = _share.Kind,
                                AccountKey = ComputeAccountTag((int)_share.Kind),
                            });
                        else
                            LogDetail(UiText.Get("String.Code.MainWindow.Settings.3e0c997124") + batch[j].Name);
                    }
                }
            }

            // 免转存兜底（2026-12-05）：只有「这家网盘本来就支持免转存直链」时才做 ——
            // 阿里/迅雷必须转存，没有这条路。失败也只记日志，绝不影响已转存成功的那部分。
            if (failedBatches.Count > 0)
            {
                if (!LinkRoutePolicy.SupportsNoSaveDirectLink(_share.Kind))
                {
                    Log(UiText.Get("String.Code.MainWindow.Settings.10240a476a") + failedBatches.Count + UiText.Get("String.Code.MainWindow.Settings.ff7a5e674a") + PanUrlParser.DisplayNameOf(_share.Kind)
                        + UiText.Get("String.Code.MainWindow.Settings.a821102bd8"));
                }
                else
                {
                    int recovered = 0;
                    foreach (var batch in failedBatches)
                    {
                        ct.ThrowIfCancellationRequested();
                        try
                        {
                            var alt = await NoSaveGetItemsAsync(batch, ct).ConfigureAwait(true);
                            if (alt != null && alt.Count > 0)
                            {
                                items.AddRange(alt);
                                recovered += alt.Count;
                            }
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (Exception ex)
                        {
                            LogDetail(UiText.Get("String.Code.MainWindow.Settings.70a9b85970") + ex.Message);
                        }
                    }
                    Log(UiText.Get("String.Code.MainWindow.Settings.557368cabc") + recovered + UiText.Get("String.Code.MainWindow.Settings.0cef550d81")
                        + failedBatches.Count + UiText.Get("String.Code.MainWindow.Settings.886f61a7f3"));
                }
            }
            return items;
        }


        private void LoadSettingsToUi()
        {
            // 置位期间控件赋值会触发 SelectionChanged/Click，必须挡住，
            // 否则会用"界面上的默认值"反向覆盖用户已保存的配置。
            _applyingSettings = true;
            try
            {
                // 🚨 2026-11-07：全局并发下拉已从设置页删除（只留「四网盘分别设置」按钮）。
                //    这里不再回填任何全局线程控件；_settings.Threads 保留作为老配置回落基准，
                //    由下方「四网盘分别设置」弹窗按各家上限给出具体值。
                HddThreadsBox.SelectedIndex = HddPresetToIndex(_settings.HddMaxConcurrency);
                // 2026-11-02：并发数改成下拉，索引 = 值 - 1。
                // 2026-12-05：下拉从 1~6 收到 1~3（固态盘上限 3；机械盘运行期强制 1）。
                // 下拉必须显示**真正生效**的值：机械盘上无论配置写的是几，实际只跑 1 个，
                // 还显示 3 就是在展示一个并不存在的选项。
                RefreshConcurrentBoxForDisk();
                OutDirBox.Text = _settings.OutDir;
                // 启动回填不算「改目录」：先记下来，之后发现变化才弹磁盘检测
                _lastDiskHintDir = _settings.OutDir;
                AutoCleanCheck.IsChecked = _settings.AutoClean;
                // 严格校验（默认关 = 快速校验）
                StrictVerifyCheck.IsChecked = _settings.StrictVerify;
                // 2026-11-01（用户拍板方案 B）：设置页「分片/缓存根目录」输入框已整块删除，
                // 这里不再回填任何控件。
                // ⚠️ 不要顺手把 PartsRoot 也清空 —— 老配置里它可能指向一个真实存在的老分片目录，
                //    AllPartsRoots() 还要靠它去扫历史 .qparts 残留（见 MainWindow.Download.cs）。
                // 2026-11-22：落盘方式已下架（恒共写），设置页没有对应控件了。
                SyncMaxTotalSpeedBox();
                CloseActionBox.SelectedIndex = (int)_settings.OnCloseButton;
                // 剪贴板自动解析（默认开）。注意这里**只回填控件**：真正的注册在窗口句柄
                // 建好之后由 AttachWindowHooks→ApplyClipboardListener 做。
                ClipboardAutoParseCheck.IsChecked = _settings.ClipboardAutoParse;
                // 跟随系统代理（默认关 = 直连）
                UseSystemProxyCheck.IsChecked = _settings.UseSystemProxy;
                // 链接池换链加速（默认关）：AltLinks >= 2 视为开启。
                // 两段单选必须显式各设一次，否则两段都不选中、滑块会停在错误位置。
                if (_settings.AltLinks >= 2)
                    LinkPoolOnRadio.IsChecked = true;
                else
                    LinkPoolOffRadio.IsChecked = true;
                // 外观主题：把配置里的选择回填到三个单选（_applyingSettings 已挡掉 Checked）
                SyncThemeRadios();
                // 速度档位（标准/输出/超载）：同样在 _applyingSettings 里回填，不回写配置。
                SyncSpeedTierRadios();

                // 多网盘凭证回填。明文直接显示在输入框里 —— 它们只在本机、只给本机用户看，
                // 且落盘是加密的；这里再遮成圆点反而会让用户没法核对是否粘对。
                try
                {
                    UcCookieBox.Text = _settings.UcCookie ?? "";
                    // 回填：优先可续期的 refresh_token；只有短期令牌时带 at: 前缀显示，
                    // 让用户一眼看出"这条两小时后会失效"，而不是以为永久有效。
                    AliyunTokenBox.Text = !string.IsNullOrEmpty(_settings.AliyunRefreshToken)
                        ? _settings.AliyunRefreshToken
                        : (!string.IsNullOrEmpty(_settings.AliyunAccessToken)
                            ? "at:" + _settings.AliyunAccessToken
                            : "");
                    XunleiTokenBox.Text = _settings.XunleiPanToken ?? "";
                    // ⚠️ 不再回填 x-captcha-token：登录页已删掉那个输入框
                    //    （XunleiClient.InitCaptchaAsync() 会自动申请，见 AGENTS.md 10.3）。
                    //    _settings.XunleiCaptchaToken 字段保留，只作为自动申请失败时的历史兜底。
                }
                catch
                {
                    // 回填的是设置页控件，旧布局里可能不存在；抛了之后各框保持 XAML 默认空值，_settings 本身不受影响，后面的 Refresh* 照常执行。
                }

                // 内嵌登录的可用性（运行时缺失时置灰按钮，不阻塞任何东西）
                RefreshUcRuntimeStatus();
                // 四张网盘卡的状态（已登录 / 凭证已保存 / 未登录）
                RefreshPanCards();
                // 🚨 2026-11-08 修「未登录冷启动时『当前状态』卡下面四行不显示」：
                //    RefreshPanStateList 原来只在登录动作(SyncLoginPageState)/验证结束/
                //    主题切换/阿里续期这几条路径被调，未登录冷启动时没有任何一条会触发它，
                //    导致 PanStateList 一直是空 —— 四行网盘状态(未登录+切换)根本不渲染。
                //    这里在启动回填设置时补一次，保证任何时候「当前状态」卡都画满四行。
                RefreshPanStateList();
            }
            finally
            {
                _applyingSettings = false;
            }
            // 把「跟随系统代理」告知核心层（静态开关，影响之后新建的所有连接）。
            // ⚠️ 必须在**建 QuarkClient / 起下载之前**写进去，否则首批连接仍按旧值建。
            NetworkOptions.UseSystemProxy = _settings.UseSystemProxy;
            // 把诊断日志接进界面日志框：外部启动是否成功、ShellExecute 返回码多少，
            // 都要能看到 —— 否则每次失败都只能猜。
            ShellLaunch.Log = Log;
            // 探测本机播放器，供设置页展示 + 「打开」按钮选用
            RefreshPlayerStatus();
        }


        /// <summary>
        /// 点四段网盘选择器的某一段：该段自己反色（RadioButton 模板），
        /// 然后打开**这一家**的连接数弹窗。只决定「要调哪家」，不改变任何下载行为。
        /// </summary>
        private void OnPerPanSegmentChecked(object sender, RoutedEventArgs e)
        {
            if (_applyingSettings) return;
            if (BlockSettingsWhenBusy(sender)) return;

            PanKind kind = PanKind.Quark;
            if (ReferenceEquals(sender, PanThreadUcRadio)) kind = PanKind.Uc;
            else if (ReferenceEquals(sender, PanThreadAliyunRadio)) kind = PanKind.Aliyun;
            else if (ReferenceEquals(sender, PanThreadXunleiRadio)) kind = PanKind.Xunlei;

            OpenPerPanThreadsDialog(kind);
        }

        /// <summary>四段选择器/弹窗里用的网盘全名。</summary>
        private static string PanThreadsNameOf(PanKind kind)
        {
            switch (kind)
            {
                case PanKind.Uc: return UiText.Get("String.Code.MainWindow.Settings.bb15aecd82");
                case PanKind.Aliyun: return UiText.Get("String.Code.MainWindow.Settings.d4318446d1");
                case PanKind.Xunlei: return UiText.Get("String.Code.MainWindow.Settings.f114fe848e");
                default: return UiText.Get("String.Code.MainWindow.Settings.c4299af0da");
            }
        }

        /// <summary>每家一句「为什么要这么设」的说明（与旧四家弹窗同一套文案）。</summary>
        private static string PanThreadsHintOf(PanKind kind)
        {
            switch (kind)
            {
                case PanKind.Uc: return UiText.Get("String.Code.MainWindow.Settings.b4c3b9d6b4");
                case PanKind.Aliyun: return UiText.Get("String.Code.MainWindow.Settings.e14aa16d26");
                case PanKind.Xunlei: return UiText.Get("String.Code.MainWindow.Settings.034cfc6615");
                default: return UiText.Get("String.Code.MainWindow.Settings.ecf915d3fb");
            }
        }

        /// <summary>
        /// 单家网盘连接数弹窗（2026-12-05 完全重做，四家共用）。
        /// <para>
        /// 脱离旧样式：白底窗口、不用灰底+白卡的三层结构；表单改成「标签在上、控件在下」
        /// （Fluent 2 / Material 3 的 field 布局）；底部右对齐，主按钮实心、次按钮文字。
        /// 旧版三处硬伤（无主次按钮、说明重复、三栏挤两行）一并消失。
        /// </para>
        /// </summary>
        private void OpenPerPanThreadsDialog(PanKind kind)
        {
            string name = PanThreadsNameOf(kind);
            string hintText = PanThreadsHintOf(kind);

            var dlg = new Window
            {
                Owner = this,
                Title = name + UiText.Get("String.Code.MainWindow.Settings.baadc0b120"),
                ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
            };
            // 216 → 240：下拉框下面多了一行辅助说明（helper text），
            // 不加高度的话会把按钮行顶出窗口底部。
            DialogChrome.StyleWindow(dlg, 420, 268);
            // 白底：现代 modal 的内容区是「一张纸」，不是灰底上再摆一张白卡。
            var surface = TryFindResource("SurfaceBrush") as Brush;
            if (surface != null) dlg.Background = surface;

            var root = DialogChrome.DialogRoot();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // 说明
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // 表单
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // 按钮

            var hint = new TextBlock
            {
                Text = hintText,
                FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap,
            };
            hint.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            Grid.SetRow(hint, 0);
            root.Children.Add(hint);

            int[] presets = kind == PanKind.Xunlei
                ? SpeedTier.VisiblePresets(XunleiThreadPresets, _settings.SpeedTier)
                : SpeedTier.VisiblePresets(ThreadPresets, _settings.SpeedTier);

            var form = new StackPanel { Margin = new Thickness(0, 20, 0, 0) };

            // 2026-12-06（用户要求）：标签行右侧显示当前值与「默认」标记 ——
            // 横向滚轮里选项只放数字，单位与默认标记得有地方说清楚，
            // 否则「512」与「512 条（默认）」的信息就丢了。
            var labelRow = new Grid();
            labelRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            labelRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var label = new TextBlock
            {
                Text = UiText.Get("String.Code.MainWindow.Settings.baadc0b120"),
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            labelRow.Children.Add(label);

            var valueText = new TextBlock
            {
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
            };
            valueText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            Grid.SetColumn(valueText, 1);
            labelRow.Children.Add(valueText);

            form.Children.Add(labelRow);

            int def = DefaultThreadsFor(kind);
            var labels = new List<string>(presets.Length);
            foreach (int v in presets) labels.Add(v.ToString());

            var picker = new GeZi.Controls.HorizontalWheelPicker { Margin = new Thickness(0, 6, 0, 0) };
            picker.SetItems(labels, PresetIndexIn(presets, ThreadsFor(kind)));
            form.Children.Add(picker);

            Action syncValueText = () =>
            {
                int i = picker.SelectedIndex;
                if (i < 0 || i >= presets.Length) { valueText.Text = ""; return; }
                valueText.Text = presets[i] + UiText.Get("String.Code.MainWindow.Settings.500daa7f41") + (presets[i] == def ? UiText.Get("String.Code.MainWindow.Settings.4efbadb0ba") : "");
            };
            syncValueText();

            // 2026-12-05 用户要求：把那句话放成下拉框的辅助说明（helper text）。
            // 不是塞在按钮行左边的空白里 —— 那是“没地方放了”的样子。
            // 表单里“输入框 → 一行小字说明”是现代界面的固定语法：字跟着它解释的控件。
            var boxTip = new TextBlock
            {
                Text = UiText.Get("String.Code.MainWindow.Settings.e32b9690f9"),
                FontSize = 11.5,
                Margin = new Thickness(0, 8, 0, 0),
                TextWrapping = TextWrapping.Wrap,
            };
            boxTip.SetResourceReference(TextBlock.ForegroundProperty, "TextTertiaryBrush");
            form.Children.Add(boxTip);

            Grid.SetRow(form, 1);
            root.Children.Add(form);

            picker.SelectedIndexChanged += (s2, e2) =>
            {
                syncValueText();
                if (picker.SelectedIndex < 0 || picker.SelectedIndex >= presets.Length) return;
                WritePerPanThreads(kind, presets[picker.SelectedIndex]);
            };

            // 分隔线 + 右对齐按钮：完成是实心主按钮，恢复默认是文字按钮。
            var footer = new StackPanel { Margin = new Thickness(0, 22, 0, 0) };
            var divider = new Border { Height = 1, Margin = new Thickness(0, 0, 0, 14) };
            divider.SetResourceReference(Border.BackgroundProperty, "BorderBrushSoft");
            footer.Children.Add(divider);

            var resetBtn = DialogChrome.SecondaryButton(UiText.Get("String.Code.MainWindow.Settings.5d152db54f"));
            resetBtn.ToolTip = UiText.Get("String.Code.MainWindow.Settings.ea4b0a1e68");
            var okBtn = new Button { Content = UiText.Get("String.Code.MainWindow.Settings.bf394f467c"), MinWidth = 88 };
            var primaryStyle = TryFindResource("PrimaryButton") as Style;
            if (primaryStyle != null) okBtn.Style = primaryStyle;
            okBtn.Click += (s2, e2) => { dlg.Close(); };

            resetBtn.Click += (s2, e2) =>
            {
                picker.SelectedIndex = PresetIndexIn(presets, DefaultThreadsFor(kind));
            };

            var btns = DialogChrome.ButtonRow(resetBtn, okBtn);
            footer.Children.Add(btns);
            Grid.SetRow(footer, 2);
            root.Children.Add(footer);

            // 关闭弹窗后取消四段的选中：它只是「按下去开弹窗」的临时状态，
            // 不应留下一个永久反色的段（用户 2026-12-05 指出）。
            dlg.Closed += (s2, e2) =>
            {
                bool prev = _applyingSettings;
                _applyingSettings = true;
                try
                {
                    PanThreadQuarkRadio.IsChecked = false;
                    PanThreadUcRadio.IsChecked = false;
                    PanThreadAliyunRadio.IsChecked = false;
                    PanThreadXunleiRadio.IsChecked = false;
                }
                finally
                {
                    _applyingSettings = prev;
                }
            };

            // 2026-12-06（用户要求）：弹窗开着的时候，电脑的 ← / → 就能调档位 ——
            // 即使焦点落在「完成」「恢复默认」上也要能调。方向键在按钮上没有默认行为，
            // 所以在 Window 的 PreviewKeyDown 里统一转给选择器；焦点在它自己身上时也走同一条路。
            dlg.PreviewKeyDown += (s2, e2) =>
            {
                if (picker.HandleNavigationKey(e2.Key)) e2.Handled = true;
            };

            dlg.Content = root;
            // 2026-12-06：按内容取高度 —— 写死 268 会在「完成」下面留一大片空白（用户截图指出）。
            DialogChrome.FitToContent(dlg, root, 420);
            dlg.ShowDialog();
        }

        /// <summary>往卡片里加一行「网盘名 + 简短说明 + 下拉」三栏（现代简约）。</summary>
        private void AddPerPanRow(StackPanel parent, Dictionary<PanKind, ComboBox> boxes,
            int[] presets, PanKind kind, string label, string hint)
        {
            var line = new Grid { Margin = new Thickness(0, 0, 0, 14) };
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(132) });

            var name = new TextBlock
            {
                Text = label,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
            };
            name.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            Grid.SetColumn(name, 0);
            line.Children.Add(name);

            var desc = new TextBlock
            {
                Text = hint,
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0),
            };
            desc.SetResourceReference(TextBlock.ForegroundProperty, "TextTertiaryBrush");
            Grid.SetColumn(desc, 1);
            line.Children.Add(desc);

            var box = new ComboBox
            {
                Height = 34,
                Style = TryFindResource("AppComboBox") as Style,
                ItemContainerStyle = TryFindResource("AppComboBoxItem") as Style,
                ToolTip = hint,
            };
            // 🚨 2026-11-07：不再加「跟随全局」这一项 —— 设置页的全局并发下拉已删，
            //    四家直接显示各自当前生效的默认线程数（按各家服务端上限取好）。
            // 🚨 2026-11-08：候选档位由调用方按速度档位的天花板过滤后传进来。
            //    等于「默认值」的那一档额外标上 (默认)，让用户一眼知道哪个是默认。
            int def = DefaultThreadsFor(kind);
            foreach (int v in presets)
                box.Items.Add(new ComboBoxItem
                {
                    Content = v == def ? v.ToString() + UiText.Get("String.Code.MainWindow.Settings.b14c5e0d5e") : v.ToString() + UiText.Get("String.Code.MainWindow.Settings.500daa7f41")
                });
            Grid.SetColumn(box, 2);
            line.Children.Add(box);

            boxes[kind] = box;
            parent.Children.Add(line);
        }

        /// <summary>写一个网盘的线程覆盖值并即时落盘 + 重建调度器。</summary>
        private void WritePerPanThreads(PanKind kind, int value)
        {
            switch (kind)
            {
                case PanKind.Uc: _settings.ThreadsUc = value; break;
                case PanKind.Aliyun: _settings.ThreadsAliyun = value; break;
                case PanKind.Xunlei: _settings.ThreadsXunlei = value; break;
                default: _settings.ThreadsQuark = value; break;
            }
            ApplySettings();
        }


        // ======================= 速度档位：标准 / 输出 / 超载（2026-11-08） =======================
        // 用户原话：「默认是标准,往右又可以选输出,再选就是超载.原本标准是滑块是白色
        // 到输出时变为金色到超载时变为红色.标准模式就是让线程只能选择到最高512,
        // 输出模式可以最高到2048.超载模式最高可选...4096」。
        //
        // 🚨 语义是「**天花板**」不是「预设值」：
        //    档位只决定「最多能开多少连接」，实际并发仍由「线程设置」里四家各自的值决定
        //    （ThreadsFor / DefaultThreadsFor → MaxParallelFor → SpeedTier.Ceiling）。
        //    缩进那个滑块只是表达当前档位的颜色，本身不控制任何东西。
        //
        // 🚨 颜色绝不能直接拿主题画刷：主题画刷是共享实例，可能已被 Freeze，
        //    对冻结画刷做 ColorAnimation 会抛 InvalidOperationException。
        //    所以这里一律 new SolidColorBrush，并对它做动画。
        // 2026-12-06：标准档的底色已抽成主题资源 SpeedStandardThumbColor（见 Colors.*.xaml），
        // 不再在这里写死 —— 写死就得等代码回调才能跟换肤，换肤动画中间会露旧色。
        private static readonly Color SpeedBoostColor = Color.FromRgb(0xD4, 0xA0, 0x17);      // 金
        private static readonly Color SpeedOverloadColor = Color.FromRgb(0xD9, 0x3F, 0x3F);   // 红

        /// <summary>档位单选被切换。写盘 → 夹掉四家超额值 → 重建调度器 → 动画换色。</summary>
        private void OnSpeedTierChanged(object sender, RoutedEventArgs e)
        {
            if (_applyingSettings) return;

            int tier;
            if (ReferenceEquals(sender, SpeedBoostRadio)) tier = SpeedTier.Boost;
            else if (ReferenceEquals(sender, SpeedOverloadRadio)) tier = SpeedTier.Overload;
            else if (ReferenceEquals(sender, SpeedStandardRadio)) tier = SpeedTier.Standard;
            else tier = SpeedTier.Normalize(_settings.SpeedTier);   // 不认识的来源 → 保持原档

            bool changed = SpeedTier.Normalize(_settings.SpeedTier) != tier;
            _settings.SpeedTier = tier;
            ApplySpeedTierVisual(true);
            if (!changed) return;

            // 切到更低档位时，四家里**已经配得比新天花板还高**的值必须夹下来，
            // 否则用户会以为「我选了标准，怎么还跑 4096」。
            // ⚠️ 只夹 > ceiling 的；0 表示「未单独配置」，必须原样保留（0 走回落基准）。
            int ceiling = SpeedTier.Ceiling(tier);
            bool clamped = false;
            if (_settings.ThreadsQuark > ceiling) { _settings.ThreadsQuark = ceiling; clamped = true; }
            if (_settings.ThreadsUc > ceiling) { _settings.ThreadsUc = ceiling; clamped = true; }
            if (_settings.ThreadsAliyun > ceiling) { _settings.ThreadsAliyun = ceiling; clamped = true; }
            if (_settings.ThreadsXunlei > ceiling) { _settings.ThreadsXunlei = ceiling; clamped = true; }

            // 🚨 不回写 _settings.Threads（2026-11-07 红线）：它只是「未单独配置」时的回落基准，
            //    被 SpeedTier 的 ceiling 通过 MaxParallelFor 再夹一道就够了。

            SettingsStore.Save(_settings);
            // 捕获点 4/4：这条路径**不走** ApplySettings，而且上面刚夹过四个 per-pan 值 ——
            // 不重建快照的话 ThreadsFor 还会拿夹之前的旧值。
            RebuildPolicy();
            RecreateScheduler();

            Log(string.Format(UiText.Get("String.Code.MainWindow.Settings.d44e500fcd"), SpeedTier.Name(tier), SpeedTier.Hint(tier)));
            if (clamped)
                ShowIslandNotice(string.Format(UiText.Get("String.Code.MainWindow.Settings.cf11696759"),
                    SpeedTier.Name(tier), ceiling));
        }

        /// <summary>
        /// 把当前档位画到滑块上（首次赋值不做动画）。
        /// <para>
        /// 2026-12-06（用户反馈）：“标准”档不再由代码赋固定颜色，而是**绑主题资源**
        /// <c>SpeedStandardThumbBrush</c>。原来颜色在代码里算，换肤要等
        /// <c>PlayThemeReveal</c> 的回调才重计 —— 扩散动画那 400ms 里还是旧颜色，
        /// 深色界面中间一块白就是这么来的（链接池开关直接绑 SurfaceBrush，
        /// 所以它丝滑）。现在两者机制一致：主题字典一换，滑块立刻跟上。
        /// </para>
        /// </summary>
        private void ApplySpeedTierVisual(bool animate)
        {
            if (SpeedThumb == null) return;

            int tier = SpeedTier.Normalize(_settings.SpeedTier);

            if (tier != SpeedTier.Boost && tier != SpeedTier.Overload)
            {
                // 标准档：从金/红切回来时先走一次 200ms 过渡，
                // 结束后把 Background 交还给 DynamicResource（之后换肤无需任何回调）。
                Color std = SpeedStandardThumbColor();
                var cur = SpeedThumb.Background as SolidColorBrush;
                if (animate && cur != null && !cur.IsFrozen && cur.Color != std)
                {
                    cur.BeginAnimation(SolidColorBrush.ColorProperty, null);
                    var fade = new ColorAnimation
                    {
                        From = cur.Color,
                        To = std,
                        Duration = new Duration(TimeSpan.FromMilliseconds(200)),
                        FillBehavior = FillBehavior.Stop,
                    };
                    fade.Completed += (s, e) =>
                    {
                        SpeedThumb.BeginAnimation(Border.BackgroundProperty, null);
                        SpeedThumb.SetResourceReference(Border.BackgroundProperty, "SpeedStandardThumbBrush");
                    };
                    cur.BeginAnimation(SolidColorBrush.ColorProperty, fade);
                    return;
                }
                SpeedThumb.BeginAnimation(Border.BackgroundProperty, null);
                SpeedThumb.SetResourceReference(Border.BackgroundProperty, "SpeedStandardThumbBrush");
                return;
            }

            Color target = tier == SpeedTier.Boost ? SpeedBoostColor : SpeedOverloadColor;
            Color from = SpeedStandardThumbColor();
            var brush = SpeedThumb.Background as SolidColorBrush;
            if (brush != null && !brush.IsFrozen) from = brush.Color;

            if (!animate || from == target)
            {
                SpeedThumb.BeginAnimation(Border.BackgroundProperty, null);
                SpeedThumb.Background = new SolidColorBrush(target);
                return;
            }

            // 金/红是与主题无关的强调色：自己持有一个可动画的画刷，
            // 动画结束后回写 base value（与原来 FillBehavior=Stop 的理由相同）。
            var own = new SolidColorBrush(from);
            SpeedThumb.BeginAnimation(Border.BackgroundProperty, null);
            SpeedThumb.Background = own;
            var anim = new ColorAnimation
            {
                From = from,
                To = target,
                Duration = new Duration(TimeSpan.FromMilliseconds(200)),
                FillBehavior = FillBehavior.Stop,
            };
            anim.Completed += (s, e) =>
            {
                own.BeginAnimation(SolidColorBrush.ColorProperty, null);
                own.Color = target;
            };
            own.BeginAnimation(SolidColorBrush.ColorProperty, anim);
        }

        /// <summary>从主题资源里取“标准”档滑块当前主题的底色（不保留引用）。</summary>
        private Color SpeedStandardThumbColor()
        {
            var b = TryFindResource("SpeedStandardThumbBrush") as SolidColorBrush;
            return b != null ? b.Color : Color.FromRgb(0xFF, 0xFF, 0xFF);
        }

        /// <summary>把配置里的档位回填到三个单选上（不触发 OnSpeedTierChanged）。</summary>
        private void SyncSpeedTierRadios()
        {
            int tier = SpeedTier.Normalize(_settings.SpeedTier);
            bool prev = _applyingSettings;
            _applyingSettings = true;
            try
            {
                SpeedStandardRadio.IsChecked = tier == SpeedTier.Standard;
                SpeedBoostRadio.IsChecked = tier == SpeedTier.Boost;
                SpeedOverloadRadio.IsChecked = tier == SpeedTier.Overload;
            }
            finally
            {
                _applyingSettings = prev;
            }
            // 回填时不做动画：窗口刚起来，动画只会让人以为"刚才变了什么"。
            ApplySpeedTierVisual(false);
        }

        /// <summary>全场总速上限变更（0 = 不限，其余是 KB/s 档位）。</summary>
        private void OnMaxTotalSpeedChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_applyingSettings) return;
            int idx = MaxTotalSpeedBox.SelectedIndex;
            if (idx < 0 || idx >= MaxTotalSpeedPresets.Length) idx = 0;
            _settings.MaxTotalSpeedKb = MaxTotalSpeedPresets[idx];

            // 🚨 2026-12-04（审计发现）：这里原来**只改内存** —— 既不落盘，也不走
            // ApplySettings，于是「改完全局限速直接关程序」= 改动丢失，
            // 下次启动又是旧值（用户视角：限速开关坏了）。
            // 其余设置项都走 ApplySettings → SettingsStore.Save，这里必须自己补。
            try
            {
                SettingsStore.Save(_settings);
                // 捕获点 3/4：这条路径**不走** ApplySettings，漏了就是「限速改了不生效」。
                RebuildPolicy();
                LogDetail(UiText.Get("String.Code.MainWindow.Settings.26efbf88f1") + (MaxTotalSpeedPresets[idx] > 0
                    ? MaxTotalSpeedPresets[idx] + " KB/s" : UiText.Get("String.Code.MainWindow.Settings.2e6789ec7c"))
                    + UiText.Get("String.Code.MainWindow.Settings.ff2828f2e2"));
            }
            catch (Exception ex)
            {
                LogDetail(UiText.Get("String.Code.MainWindow.Settings.2b676f885b") + ex.Message);
            }
        }

        /// <summary>把配置里的总速上限回填到下拉框（不触发 OnMaxTotalSpeedChanged）。</summary>
        private void SyncMaxTotalSpeedBox()
        {
            int kb = _settings.MaxTotalSpeedKb;
            int best = 0, bestDiff = int.MaxValue;
            for (int i = 0; i < MaxTotalSpeedPresets.Length; i++)
            {
                int diff = Math.Abs(MaxTotalSpeedPresets[i] - kb);
                if (diff < bestDiff) { bestDiff = diff; best = i; }
            }

            bool prev = _applyingSettings;
            _applyingSettings = true;
            try
            {
                MaxTotalSpeedBox.SelectedIndex = best;
            }
            finally
            {
                _applyingSettings = prev;
            }
        }

        /// <summary>
        /// 上一次提示过介质判定的下载目录；null = 还没有记录（启动回填阶段不弹窗）。
        /// </summary>
        private string _lastDiskHintDir;

        /// <summary>
        /// 下载目录变了就告诉用户「这块盘是什么」（用户 2026-11-22 要求）。
        ///
        /// <para>
        /// 2026-11-22：落盘方式下架后，这个弹窗只报介质，不再提顺序写/共写，
        /// 也不再问「要不要按介质改成另一个」—— 已经没有可选项了。
        /// </para>
        /// <para>
        /// 只在**目录真的变了**的时候弹：设置页里改并发、粘凭证都不触发；
        /// 启动回填时 <c>_lastDiskHintDir</c> 还没值，只记下不弹，免得每次开机糊一脸。
        /// </para>
        /// </summary>
        private void HintDiskMediaIfOutDirChanged()
        {
            string dir = _settings?.OutDir;
            if (string.Equals(_lastDiskHintDir, dir, StringComparison.OrdinalIgnoreCase)) return;

            bool firstTime = _lastDiskHintDir == null;
            _lastDiskHintDir = dir;
            if (firstTime || string.IsNullOrEmpty(dir)) return;

            try
            {
                var kind = DiskMedia.DetectForPath(dir);
                bool usb = DiskMedia.IsUsbAttached(dir);
                string media = DiskMedia.Describe(kind) + (usb ? UiText.Get("String.Code.MainWindow.Settings.1aa95a3949") : "");

                AppDialog.Show(this,
                    // 2026-12-04（T52）：原来这里写「落盘方式：共写（先按大小预分配，再分段写入）」——
                    // 落盘方式早就下架成恒共写、设置页也没有对应控件了，
                    // 这句话会让人以为「是不是有个模式我没设」。改成说明「不需要选」。
                    UiText.Get("String.Code.MainWindow.Settings.c0b0deedf4") + dir + Environment.NewLine
                        + UiText.Get("String.Code.MainWindow.Settings.cf8b884315") + media + Environment.NewLine
                        + UiText.Get("String.Code.MainWindow.Settings.b1de8b4c3f"),
                    UiText.Get("String.Code.MainWindow.Settings.31688182bb"), MessageBoxButton.OK);
            }
            catch (Exception ex)
            {
                // 提示失败绝不能影响改目录本身
                LogDetail(UiText.Get("String.Code.MainWindow.Settings.8700f220e0") + ex.Message);
            }
        }

        /// <summary>在一组候选档位里找与 <paramref name="value"/> 最接近的下标。</summary>
        private static int PresetIndexIn(int[] presets, int value)
        {
            if (presets == null || presets.Length == 0) return 0;
            int best = 0;
            int bestDiff = int.MaxValue;
            for (int i = 0; i < presets.Length; i++)
            {
                int d = Math.Abs(presets[i] - value);
                if (d < bestDiff)
                {
                    bestDiff = d;
                    best = i;
                }
            }
            return best;
        }


        /// <summary>
        /// 设置改为**即时生效**，不再有「保存设置」按钮。
        /// 各控件的触发时机（见 MainWindow.xaml 的事件绑定）：
        ///   · ComboBox  → SelectionChanged（选中即生效）
        ///   · CheckBox  → Click（勾选即生效）
        ///   · TextBox   → LostFocus（移开焦点才生效）+ KeyDown 回车立刻生效
        /// 为什么文本框不用 TextChanged：每敲一个字符都会 RecreateScheduler()，
        /// 正在下载时反复重建调度器代价很大，而且中间态（如 "1" → "12"）会被
        /// 当成有效值落盘。用 LostFocus 是最稳的折中。
        /// _applyingSettings 是重入保护：LoadSettingsToUi() 里给控件赋值同样会
        /// 触发 SelectionChanged/Click，若不挡住会在启动时把默认值写回覆盖用户配置。
        /// </summary>
        private void OnSettingChanged(object sender, RoutedEventArgs e)
        {
            if (_applyingSettings) return;
            ApplySettings();
        }


        /// <summary>
        /// 按当前下载目录的盘型刷新「同时下载任务数」下拉：显示**生效值**（机械盘 = 1），
        /// 机械盘上直接禁用，并把原因写进 ToolTip。
        ///
        /// 2026-12-05 用户要求：下拉里不能出现「配置写 3、实际只跑 1」这种对不上的状态。
        /// 注意配置值本身不回写（见 ApplySettings 里的注释）—— 用户换回固态盘时，
        /// 原来的 3 还在。
        /// </summary>
        private void RefreshConcurrentBoxForDisk()
        {
            bool prev = _applyingSettings;
            _applyingSettings = true;
            try
            {
                int eff = EffectiveConcurrentTasks();
                if (eff < 1) eff = 1;
                if (eff > 3) eff = 3;
                if (ConcurrentBox != null) ConcurrentBox.SelectedIndex = eff - 1;

                bool hdd = false;
                try
                {
                    hdd = _settings != null && !string.IsNullOrEmpty(_settings.OutDir)
                        && GeZi.DownloadEngine.Storage.DiskMedia.TreatsAsHdd(_settings.OutDir);
                }
                catch
                {
                    // 探测失败：保持下拉可用，实际调度已由 EffectiveConcurrentTasks 兜底
                }

                if (ConcurrentBox != null)
                {
                    // 2026-12-05 用户要求：**不要禁用**。一个点不开的下拉会让人以为界面坏了；
                    // 允许展开看选项，选完再改回 1 并用灵动岛说明原因（见 OnGuardedSettingChanged）。
                    ConcurrentBox.IsEnabled = true;
                    ConcurrentBox.ToolTip = hdd
                        ? UiText.Get("String.Code.MainWindow.Settings.a4473ca34d")
                        : UiText.Get("String.Code.MainWindow.Settings.9f15e668bc");
                }
            }
            finally
            {
                _applyingSettings = prev;
            }
        }


        /// <summary>
        /// 机械盘上「同时下载任务数」被锁在 1：下拉可以展开，但选完会被改回去。
        /// </summary>
        private bool IsConcurrentLockedToHdd()
        {
            try
            {
                return _settings != null && !string.IsNullOrEmpty(_settings.OutDir)
                    && GeZi.DownloadEngine.Storage.DiskMedia.TreatsAsHdd(_settings.OutDir);
            }
            catch
            {
                // 探测失败按未锁定处理：不要因为一次探测异常就把用户的选择吞掉
                return false;
            }
        }


        /// <summary>
        /// 把「机械盘连接上限」的字节档位映射成下拉框索引（取最接近的档）。
        /// 老配置文件里没有这个字段时会被 Settings.Load 补成 128，这里再兜一次。
        /// </summary>
        private static int HddPresetToIndex(int threads)
        {
            int best = 3, bestDiff = int.MaxValue;
            for (int i = 0; i < HddThreadPresets.Length; i++)
            {
                int diff = Math.Abs(HddThreadPresets[i] - threads);
                if (diff < bestDiff) { bestDiff = diff; best = i; }
            }
            return best;
        }


        /// <summary>文本框里按回车 = 立刻生效（不必先点别处）。</summary>
        private void OnSettingKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            if (_applyingSettings) return;
            ApplySettings();
            e.Handled = true;
        }


        /// <summary>
        /// 从界面读取全部设置项 → 落盘 → 重建调度器。
        /// 由 OnSettingChanged / OnSettingKeyDown 调用；没有"保存"按钮了。
        /// </summary>
        private void ApplySettings()
        {
            try
            {
                // 2026-11-02：下拉选择，索引 + 1 = 并发数；空选时回落默认 3。
                int conc = ConcurrentBox.SelectedIndex >= 0 ? ConcurrentBox.SelectedIndex + 1 : 3;

                // 🚨 2026-11-07：**不再写 `_settings.Threads`**。
                //   全局并发下拉已删除，并发数唯一来源是 per-pan 的 ThreadsFor(PanKind)。
                //   这里原来有 `_settings.Threads = SelectedThreads();`，
                //   它会把这个只该当「回落基准」的字段回写成"当前生效值"，
                //   导致 per-pan 调高永远被压回基准（夸克设 512 无效的真因之一）。

                if (conc < 1) conc = 1;
                if (conc > 3) conc = 3;   // 2026-12-05 用户要求：上限从 6 收到 3
                // 机械盘上这个下拉是禁用的、显示的是强制值 1 —— 不要把 1 反写进配置，
                // 否则用户以后把下载目录换回固态盘，会发现并发莫名其妙变成了 1。
                // （用户要的是「下拉里显示生效值」，不是「把用户的选择改掉」。）
                bool concHdd = false;
                try
                {
                    string probeDir = NormalizeDir(OutDirBox.Text);
                    concHdd = !string.IsNullOrEmpty(probeDir)
                        && GeZi.DownloadEngine.Storage.DiskMedia.TreatsAsHdd(probeDir);
                }
                catch
                {
                    // 探测失败：按普通路径写入，实际调度已由 EffectiveConcurrentTasks 兜底
                }
                if (!concHdd) _settings.ConcurrentTasks = conc;

                // ⚠️ 必须规范化：用户手输的可能是 `C:/a/b`（正斜杠），
                // 而 Path.Combine 拼文件名时用 `\` → 会得到混合斜杠路径，
                // 外部播放器（VLC）会把它当 URL 协议头而打不开（2026-10-04 实测）。
                _settings.OutDir = NormalizeDir(OutDirBox.Text);
                // 🚨 用户把输入框清空 → 存成空串 → 之后 Path.Combine("", 子目录) 是相对路径，
                // 会落到进程当前工作目录（用户会以为「文件不见了」）。
                // 这里直接补回系统下载目录，别把空值写进配置。
                if (string.IsNullOrEmpty(_settings.OutDir))
                {
                    _settings.OutDir = Path.Combine(Util.GetDownloadsFolder(), UiText.Get("String.Code.MainWindow.Settings.f7ce1a0d11"));
                    OutDirBox.Text = _settings.OutDir;
                }
                _settings.AutoClean = AutoCleanCheck.IsChecked == true;
                _settings.StrictVerify = StrictVerifyCheck.IsChecked == true;
                // 2026-11-01（方案 B）：输入框已删除，这里不再取值、不再改写 PartsRoot，
                // 也不再调 RegisterPartsDirHistory（没有入口能再改它，记历史已无意义）。
                // 2026-11-22：落盘方式已下架（恒共写），设置页没有控件可反推，
                // 老配置里的 StorageMode/StorageModeExplicit 原样保留（反序列化兼容），
                // 但不再参与任何决策（见 DiskMedia.StorageModeForPath）。
                // 机械盘连接上限：用户自己选档位（32~256）。固态盘任务不受影响。
                int hddIdx = HddThreadsBox.SelectedIndex;
                if (hddIdx < 0 || hddIdx >= HddThreadPresets.Length) hddIdx = 2;   // 默认 32（数组第 3 项，2026-12-04 拍板）
                _settings.HddMaxConcurrency = HddThreadPresets[hddIdx];
                // 全场总速上限（0 = 不限）：下拉索引 → KB/s。
                int speedIdx = MaxTotalSpeedBox.SelectedIndex;
                if (speedIdx < 0 || speedIdx >= MaxTotalSpeedPresets.Length) speedIdx = 0;
                _settings.MaxTotalSpeedKb = MaxTotalSpeedPresets[speedIdx];
                _settings.OnCloseButton = (CloseAction)Math.Max(0,
                    Math.Min(2, CloseActionBox.SelectedIndex));

                // 多网盘凭证：手动粘贴，落盘时由 SettingsStore 统一 DPAPI 加密。
                // 用 try 兜住 —— 这几个控件在旧布局里可能不存在，不能因为一个 null 就丢掉整次保存。
                try
                {
                    _settings.UcCookie = (UcCookieBox.Text ?? "").Trim();
                    {
                        // 允许用户在框里贴 at:… （短期令牌）或 rt:… / 裸 refresh_token。
                        string aliRaw = (AliyunTokenBox.Text ?? "").Trim();
                        if (aliRaw.StartsWith("at:", StringComparison.Ordinal))
                        {
                            _settings.AliyunAccessToken = aliRaw.Substring(3);
                            _settings.AliyunRefreshToken = "";
                        }
                        else
                        {
                            _settings.AliyunRefreshToken = aliRaw.StartsWith("rt:", StringComparison.Ordinal)
                                ? aliRaw.Substring(3)
                                : aliRaw;
                            _settings.AliyunAccessToken = "";
                        }
                    }
                    _settings.XunleiPanToken = (XunleiTokenBox.Text ?? "").Trim();
                    // x-captcha-token 输入框已删除，这里不再写 _settings.XunleiCaptchaToken：
                    // 自动申请的 token 由 XunleiClient 内部持有，不落盘（临时、5 分钟过期）。
                }
                catch
                {
                    // 注释写明这几个控件在旧布局里可能不存在；读不到时剩余凭证字段保持 Load 出来的旧值，紧接着的 SettingsStore.Save 不会把已存凭证写空。
                }

                SettingsStore.Save(_settings);
                // 捕获点 2/4：绝大多数设置项走这里。
                RebuildPolicy();
                RecreateScheduler();
                // 目录可能刚变（机械盘 ↔ 固态盘），并发下拉要跟着换成新的生效值/禁用态
                RefreshConcurrentBoxForDisk();
                // 2026-12-06：播放器卡的机械盘遮罩也要跟着换盘动 —— 换到固态盘就得立刻恢复可用。
                RefreshPlayerHddMask();
                // 凭证可能刚被粘贴或清空 → 四张网盘卡的状态跟着变
                RefreshPanCards();

                // 🚨 2026-11-07：日志改用**各网盘实际生效值**，不再报那个已被删除的全局值。
                //    这样用户改完设置看日志就能直接核对「我设的到底生效没有」。
                Log(string.Format(
                    UiText.Get("String.Code.MainWindow.Settings.a42fd36795"),
                    ThreadsFor(PanKind.Quark), ThreadsFor(PanKind.Uc),
                    ThreadsFor(PanKind.Aliyun), ThreadsFor(PanKind.Xunlei), conc));
            }
            catch (Exception ex)
            {
                Log(UiText.Get("String.Code.MainWindow.Settings.a4e647f201") + ex.Message);
            }
        }
    }
}
