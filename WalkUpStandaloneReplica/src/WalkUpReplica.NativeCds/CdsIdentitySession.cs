using System;
using System.Collections.Generic;
using System.Linq;
using Agilent.OpenLab.SharedServices;
using WalkUpReplica.Core;

namespace WalkUpReplica.NativeCds
{
    internal interface ICdsIdentity : IDisposable
    {
        string ConnectionString { get; }
        string Ticket { get; }
        bool IsExpired { get; }
        string[] GetRootPermissionKeys();
        CdsBridgeRole[] GetRoles();
        CdsBridgePrincipal[] GetMappedUsers();
        CdsBridgePrincipal[] GetGroups();
    }

    public sealed class CdsIdentitySession : IDisposable
    {
        private readonly ICdsIdentity identity;
        private readonly Func<ICdsInstrumentControl> createControl;
        private readonly List<CdsInstrumentSession> instruments = new List<CdsInstrumentSession>();
        private bool disposed;

        private CdsIdentitySession(ICdsIdentity identity) : this(identity, () => new CdsInstrumentControl()) { }

        internal CdsIdentitySession(ICdsIdentity identity, Func<ICdsInstrumentControl> createControl)
        {
            if (identity == null) throw new ArgumentNullException("identity");
            if (createControl == null) throw new ArgumentNullException("createControl");
            this.identity = identity;
            this.createControl = createControl;
            ValidateIdentity();
        }

        public static CdsIdentitySession Authenticate(string connectionString, string userName, string password, string domain)
        {
            if (string.IsNullOrWhiteSpace(connectionString) || string.IsNullOrWhiteSpace(userName) ||
                string.IsNullOrEmpty(password))
                throw new ArgumentException("连接地址、用户名称和密码均为必填。");
            var connection = string.IsNullOrWhiteSpace(domain)
                ? new Connection(connectionString, userName, password)
                : new Connection(connectionString, userName, domain, password);
            try { return new CdsIdentitySession(new CdsIdentity(connection)); }
            catch (Exception failure)
            {
                try { connection.Dispose(); }
                catch (Exception cleanupFailure)
                {
                    throw new AggregateException("认证失败且关闭 CDS 会话失败。", failure, cleanupFailure);
                }
                throw;
            }
        }

        public CdsInstrumentSession ConnectInstrument(string instrumentId, string projectId, TimeSpan initializationTimeout)
        {
            lock (instruments)
            {
                ValidateIdentity();
                var session = new CdsInstrumentSession(createControl());
                try
                {
                    session.ConnectAndTakeControl(identity.ConnectionString, identity.Ticket,
                        instrumentId, projectId, initializationTimeout);
                    instruments.Add(session);
                    return session;
                }
                catch (Exception failure)
                {
                    try { session.Dispose(); }
                    catch (Exception cleanupFailure)
                    {
                        throw new AggregateException("仪器连接失败且会话清理失败。", failure, cleanupFailure);
                    }
                    throw;
                }
            }
        }

        internal string[] GetRootPermissionKeys()
        {
            lock (instruments)
            {
                ValidateIdentity();
                var permissions = identity.GetRootPermissionKeys();
                ValidateIdentity();
                if (permissions == null || permissions.Length > 5000 ||
                    permissions.Any(key => string.IsNullOrWhiteSpace(key) || key.Length > 1024))
                    throw new InvalidOperationException("CDS 返回无效或过大的权限列表。");
                return permissions;
            }
        }

        internal CdsBridgeRole[] GetRoles()
        {
            lock (instruments)
            {
                ValidateIdentity();
                var roles = identity.GetRoles();
                ValidateIdentity();
                if (roles == null || roles.Length > 100 || roles.Any(role => role == null || !role.Id.HasValue ||
                    string.IsNullOrWhiteSpace(role.Name) || role.Name.Length > 256 ||
                    role.PermissionKeys == null || role.PermissionKeys.Length > 250 ||
                    role.PermissionKeys.Any(key => string.IsNullOrWhiteSpace(key) || key.Length > 1024)))
                    throw new InvalidOperationException("CDS 返回无效或过大的角色列表。");
                return roles;
            }
        }

        internal CdsBridgePrincipal[] GetMappedUsers()
        {
            lock (instruments)
            {
                ValidateIdentity();
                var users = identity.GetMappedUsers();
                ValidateIdentity();
                ValidatePrincipals(users, 100, new[] { "MappedUser" });
                return users;
            }
        }

        internal CdsBridgePrincipal[] GetGroups()
        {
            lock (instruments)
            {
                ValidateIdentity();
                var groups = identity.GetGroups();
                ValidateIdentity();
                ValidatePrincipals(groups, 200, new[] { "InternalGroup", "MappedGroup" });
                if (groups.Count(group => group.Kind == "InternalGroup") > 100 ||
                    groups.Count(group => group.Kind == "MappedGroup") > 100)
                    throw new InvalidOperationException("CDS 返回过大的组列表。");
                return groups;
            }
        }

        private static void ValidatePrincipals(CdsBridgePrincipal[] principals, int maxCount, string[] allowedKinds)
        {
            if (principals == null || principals.Length > maxCount || principals.Any(item =>
                item == null || !item.Id.HasValue || string.IsNullOrWhiteSpace(item.Name) || item.Name.Length > 256 ||
                (item.Domain != null && item.Domain.Length > 256) || !allowedKinds.Contains(item.Kind)))
                throw new InvalidOperationException("CDS 返回无效或过大的用户或组列表。");
        }

        private void ValidateIdentity()
        {
            if (disposed) throw new ObjectDisposedException("CdsIdentitySession");
            if (identity.IsExpired || string.IsNullOrWhiteSpace(identity.ConnectionString) ||
                string.IsNullOrWhiteSpace(identity.Ticket))
                throw new InvalidOperationException("CDS 用户会话无效或已过期。");
        }

        public void Dispose()
        {
            lock (instruments)
            {
                if (disposed) return;
                disposed = true;
                var failures = new List<Exception>();
                foreach (var session in instruments)
                {
                    try { session.Dispose(); }
                    catch (Exception ex) { failures.Add(ex); }
                }
                instruments.Clear();
                try { identity.Dispose(); }
                catch (Exception ex) { failures.Add(ex); }
                if (failures.Count != 0) throw new AggregateException("无法确认 CDS 会话已完全关闭。", failures);
            }
        }
    }

    internal sealed class CdsIdentity : ICdsIdentity
    {
        private readonly Connection connection;
        public CdsIdentity(Connection connection) { this.connection = connection; }
        public string ConnectionString { get { return connection.ConnectionString; } }
        // The CDS 2.8 controller takes a string ticket; container conversion is not yet verified.
#pragma warning disable 618
        public string Ticket { get { return connection.CurrentUser == null ? null : connection.CurrentUser.TicketValue; } }
#pragma warning restore 618
        public bool IsExpired { get { return connection.CurrentUser == null || connection.CurrentUser.IsExpired; } }
        public string[] GetRootPermissionKeys()
        {
            var user = connection.CurrentUser;
            if (user == null) throw new InvalidOperationException("CDS 当前用户不可用。");
            var mappedUser = connection.Security.GetMappedUserById(user.UserId);
            if (mappedUser == null) throw new InvalidOperationException("CDS 用户未找到。");
            var root = connection.ReadRoot();
            if (root == null) throw new InvalidOperationException("CDS 根范围不可用。");
            var permissions = root.GetEffectivePermissionsForUser(mappedUser);
            if (permissions == null || permissions.Any(permission => permission == null))
                throw new InvalidOperationException("CDS 返回无效权限。");
            return permissions.Select(permission => permission.Key).ToArray();
        }
        public CdsBridgeRole[] GetRoles()
        {
            var source = connection.Security.GetAllRoles();
            if (source == null) throw new InvalidOperationException("CDS 未返回角色列表。");
            var roles = source.Take(101).ToArray();
            if (roles.Length > 100 || roles.Any(role => role == null))
                throw new InvalidOperationException("CDS 返回无效或过大的角色列表。");
            return roles.Select(role =>
            {
                var permissions = role.Permissions;
                if (permissions == null) throw new InvalidOperationException("CDS 未返回角色权限。");
                var keys = permissions.Take(251).ToArray();
                if (keys.Length > 250 || keys.Any(permission => permission == null))
                    throw new InvalidOperationException("CDS 返回无效或过大的角色权限列表。");
                return new CdsBridgeRole { Id = role.Id, Name = role.Name,
                    PermissionKeys = keys.Select(permission => permission.Key).ToArray() };
            }).ToArray();
        }
        public CdsBridgePrincipal[] GetMappedUsers()
        {
            var source = connection.Security.GetAllMappedUsers();
            if (source == null) throw new InvalidOperationException("CDS 未返回映射用户列表。");
            var users = source.Take(101).ToArray();
            if (users.Length > 100 || users.Any(user => user == null))
                throw new InvalidOperationException("CDS 返回无效或过大的映射用户列表。");
            return users.Select(user => new CdsBridgePrincipal
                { Id = user.Id, Name = user.Name, Domain = user.Domain, Kind = "MappedUser" }).ToArray();
        }
        public CdsBridgePrincipal[] GetGroups()
        {
            var internalSource = connection.Security.GetAllInternalGroups();
            var mappedSource = connection.Security.GetAllMappedGroups();
            if (internalSource == null || mappedSource == null)
                throw new InvalidOperationException("CDS 未返回完整组列表。");
            var internalGroups = internalSource.Take(101).ToArray();
            var mappedGroups = mappedSource.Take(101).ToArray();
            if (internalGroups.Length > 100 || mappedGroups.Length > 100 ||
                internalGroups.Any(group => group == null) || mappedGroups.Any(group => group == null))
                throw new InvalidOperationException("CDS 返回无效或过大的组列表。");
            return internalGroups.Select(group => new CdsBridgePrincipal
                { Id = group.Id, Name = group.Name, Domain = group.Domain, Kind = "InternalGroup" })
                .Concat(mappedGroups.Select(group => new CdsBridgePrincipal
                { Id = group.Id, Name = group.Name, Domain = group.Domain, Kind = "MappedGroup" })).ToArray();
        }
        public void Dispose() { connection.Dispose(); }
    }
}
