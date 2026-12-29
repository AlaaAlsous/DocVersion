namespace DocVersion.Server.Admin;

public record AdminSettings(string Registration, long StoragePerUserBytes, long StorageTotalBytes);

public record AdminUsage(int Accounts, int NewAccounts, long StorageBytes, long LargestUserBytes);

public record AdminStatus(AdminSettings Settings, AdminUsage Usage);

public record AdminAccount(string Id, string Name, DateTime CreatedAt, long StorageBytes);

public record AdminInvite(Guid Id, string Note, DateTime CreatedAt, DateTime ExpiresAt, DateTime? UsedAt);

public record AdminInviteCreated(string Code, DateTime ExpiresAt);
