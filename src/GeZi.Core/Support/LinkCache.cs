// GeZi —— 多网盘下载器 (Multi-cloud downloader)
// Copyright (C) 2026  Yi Yuan
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU Affero General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU Affero General Public License for more details.
//
// You should have received a copy of the GNU Affero General Public License
// along with this program.  If not, see <https://www.gnu.org/licenses/agpl-3.0>.

using System;
using System.Collections.Generic;
using System.Linq;
using GeZi.Core.Models;

namespace GeZi.Core.Support
{
    /// <summary>
    /// 直链短时缓存。沿用早期原型定下的 `LINK_TTL = 600`（10 分钟）。
    ///
    /// 为什么需要：同一次会话里，用户常对同一批文件反复操作
    /// （先「导出直链」看一眼、再点「下载」、再「重试失败的」）。
    /// 没有缓存就会每次都重新打一轮取链接口 —— 而夸克对取链有频率风控，
    /// 反复问很容易触发限流，反而让**真正需要**的那次取链失败。
    ///
    /// 缓存的直链必须是**未过期**的：夸克直链带时效签名，
    /// 缓存超过 TTL 就丢弃，否则会把过期链喂给下载器（下载器虽有自愈重取，
    /// 但那是兜底路径，正常路径不该依赖它）。
    ///
    /// 线程安全：取链发生在 UI 线程的 async 流程里，但 DownloadScheduler 的
    /// 续传回调（LinkRefresher）在后台线程 —— 所以加锁保护。
    /// </summary>
    public sealed class LinkCache
    {
        /// <summary>
        /// 直链缓存有效期（秒）。取自 <see cref="LinkLifetime.CacheSeconds"/>，
        /// 必须小于服务端有效期，否则缓存命中时会直接发出死链。
        /// </summary>
        private const int TtlSeconds = LinkLifetime.CacheSeconds;

        private sealed class Entry
        {
            public string Url;
            /// <summary>写入时缓存所处的账号作用域（见 <see cref="Scope"/>）。</summary>
            public string Scope;
            public string Md5;
            public string Sha1;
            public string Sha256;
            public DateTime Stamp;
        }

        /// <summary>
        /// 缓存条目上限（2026-12-04 优化）。超过时先清过期项，仍超就按写入时间淘汰最旧的四分之一。
        /// <para>
        /// 🚨 原来 <see cref="PutLink"/> 只写不清理：过期条目只在**被再次访问**时才删。
        /// 一次批量下几千个文件就会在内存里留几千条永不访问的过期链
        /// （每条含 3 个哈希 + 完整带签名的 URL），属于无界增长。
        /// </para>
        /// </summary>
        private const int MaxEntries = 4096;

        /// <summary>
        /// 账号作用域（2026-12-04）。缓存里的直链是**拿某个账号的凭证签出来的**，
        /// 而 key 只有 fid —— 架构上从没设防过：换号/删号后只要有一处忘了 Clear，
        /// 同一个 fid 就会命中另一个账号的链（夸克的 fid 是随机串，撞不上，
        /// 但这是「靠数据巧合保证正确」）。
        /// <para>
        /// 现在每条记录记住自己写入时的作用域，作用域不同的直接当未命中；
        /// 改作用域本身会清空缓存（旧链对新账号本来也用不了）。
        /// 调用方必须每次读写前把当前账号指纹赋给它（见 MainWindow.SyncLinkCache）。
        /// </para>
        /// </summary>
        public string Scope
        {
            get { return _scope; }
            set
            {
                string next = value ?? "";
                if (string.Equals(_scope, next, StringComparison.Ordinal))
                    return;
                _scope = next;
                Clear();
            }
        }

        private string _scope = "";

        private readonly Dictionary<string, Entry> _map =
            new Dictionary<string, Entry>(StringComparer.Ordinal);
        private readonly object _lock = new object();

        /// <summary>命中且未过期时返回直链，否则返回 null。</summary>
        public string Get(string fid)
        {
            var link = GetLink(fid);
            return link == null ? null : link.DownloadUrl;
        }

        /// <summary>命中且未过期时返回带哈希的完整取链结果，否则返回 null。</summary>
        public DownloadLink GetLink(string fid)
        {
            if (string.IsNullOrEmpty(fid))
                return null;
            lock (_lock)
            {
                Entry e;
                if (!_map.TryGetValue(fid, out e))
                    return null;
                if (!string.Equals(e.Scope, _scope, StringComparison.Ordinal))
                {
                    // 不是这个账号写的 → 当成没有。宁可多取一次链，也不能把别家的链喂给下载器。
                    _map.Remove(fid);
                    return null;
                }
                if ((DateTime.UtcNow - e.Stamp).TotalSeconds > TtlSeconds)
                {
                    _map.Remove(fid);
                    return null;
                }
                return new DownloadLink
                {
                    Fid = fid,
                    DownloadUrl = e.Url,
                    Md5 = e.Md5,
                    Sha1 = e.Sha1,
                    Sha256 = e.Sha256,
                };
            }
        }

        /// <summary>写入（或刷新）一条直链。</summary>
        public void Put(string fid, string url)
        {
            PutLink(new DownloadLink { Fid = fid, DownloadUrl = url });
        }

        /// <summary>写入（或刷新）一条完整取链结果，保留内容哈希。</summary>
        public void PutLink(DownloadLink link)
        {
            if (link == null || string.IsNullOrEmpty(link.Fid) || string.IsNullOrEmpty(link.DownloadUrl))
                return;
            lock (_lock)
            {
                if (_map.Count >= MaxEntries)
                    TrimLocked();

                _map[link.Fid] = new Entry
                {
                    Url = link.DownloadUrl,
                    Scope = _scope,
                    Md5 = link.Md5,
                    Sha1 = link.Sha1,
                    Sha256 = link.Sha256,
                    Stamp = DateTime.UtcNow,
                };
            }
        }

        /// <summary>
        /// 容量治理（必须持锁调用）：先删过期项，仍超上限就丢掉最旧的四分之一。
        /// 丢掉的条目只是「下次要重新取链」，不影响正确性。
        /// </summary>
        private void TrimLocked()
        {
            DateTime now = DateTime.UtcNow;
            var expired = new List<string>();
            foreach (var kv in _map)
            {
                if ((now - kv.Value.Stamp).TotalSeconds > TtlSeconds)
                    expired.Add(kv.Key);
            }
            foreach (string key in expired)
                _map.Remove(key);

            if (_map.Count < MaxEntries)
                return;

            int drop = _map.Count / 4 + 1;
            foreach (var kv in _map.OrderBy(x => x.Value.Stamp).Take(drop).ToList())
                _map.Remove(kv.Key);
        }

        /// <summary>清空缓存。切换账号、重新解析分享时必须调用 —— 否则会拿旧账号的链。</summary>
        public void Clear()
        {
            lock (_lock)
                _map.Clear();
        }

        /// <summary>移除单条（下载器判定该链已失效时调用，避免继续命中坏链）。</summary>
        public void Invalidate(string fid)
        {
            if (string.IsNullOrEmpty(fid))
                return;
            lock (_lock)
                _map.Remove(fid);
        }
    }
}
