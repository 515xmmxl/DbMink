namespace DbMink.Providers;

public static class RedisScripts
{
    // ARGV: 1=value, 2=onlyIfExists('1'/'0'), 3=mode('keep'/'ex'/'persist'), 4=seconds
    public const string SetString = @"
local t = redis.call('TYPE', KEYS[1])['ok']
if t ~= 'none' and t ~= 'string' then return -2 end
if ARGV[2] == '1' and t == 'none' then return -1 end
local mode = ARGV[3]
if mode == 'keep' then
    local pttl = redis.call('PTTL', KEYS[1])
    redis.call('SET', KEYS[1], ARGV[1])
    if pttl > 0 then redis.call('PEXPIRE', KEYS[1], pttl) end
elseif mode == 'ex' then
    local sec = tonumber(ARGV[4])
    if not sec or sec < 1 then return -3 end
    redis.call('SET', KEYS[1], ARGV[1], 'EX', sec)
else
    redis.call('SET', KEYS[1], ARGV[1])
    redis.call('PERSIST', KEYS[1])
end
return 1";

    // ARGV: 1=field, 2=value, 3=isNew('1'/'0')
    public const string PutHashField = @"
local t = redis.call('TYPE', KEYS[1])['ok']
if t == 'none' then
    if ARGV[3] == '0' then return -1 end
    redis.call('HSET', KEYS[1], ARGV[1], ARGV[2])
    return 1
end
if t ~= 'hash' then return -2 end
if ARGV[3] == '1' and redis.call('HEXISTS', KEYS[1], ARGV[1]) == 1 then return -4 end
redis.call('HSET', KEYS[1], ARGV[1], ARGV[2])
return 1";

    public const string DeleteHashField = @"
local t = redis.call('TYPE', KEYS[1])['ok']
if t == 'none' then return -1 end
if t ~= 'hash' then return -2 end
redis.call('HDEL', KEYS[1], ARGV[1])
return 1";

    // ARGV: 1=index, 2=value
    public const string SetListAt = @"
local t = redis.call('TYPE', KEYS[1])['ok']
if t == 'none' then return -1 end
if t ~= 'list' then return -2 end
local len = redis.call('LLEN', KEYS[1])
local idx = tonumber(ARGV[1])
if not idx or idx < 0 or idx >= len then return -3 end
redis.call('LSET', KEYS[1], idx, ARGV[2])
return 1";

    // ARGV: 1=index, 2=value, 3=append('1'/'0')
    public const string InsertListAt = @"
local t = redis.call('TYPE', KEYS[1])['ok']
if t == 'none' then return -1 end
if t ~= 'list' then return -2 end
local idx = tonumber(ARGV[1])
if ARGV[3] == '1' then
    redis.call('RPUSH', KEYS[1], ARGV[2])
    return 1
end
local len = redis.call('LLEN', KEYS[1])
if not idx or idx < 0 or idx > len then return -3 end
if idx == len then
    redis.call('RPUSH', KEYS[1], ARGV[2])
else
    for i = len - 1, idx, -1 do
        redis.call('LSET', KEYS[1], i + 1, redis.call('LINDEX', KEYS[1], i))
    end
    redis.call('LSET', KEYS[1], idx, ARGV[2])
end
return 1";

    // ARGV: 1=index
    public const string RemoveListAt = @"
local t = redis.call('TYPE', KEYS[1])['ok']
if t == 'none' then return -1 end
if t ~= 'list' then return -2 end
local len = redis.call('LLEN', KEYS[1])
local idx = tonumber(ARGV[1])
if not idx or idx < 0 or idx >= len then return -3 end
for i = idx, len - 2 do
    redis.call('LSET', KEYS[1], i, redis.call('LINDEX', KEYS[1], i + 1))
end
redis.call('RPOP', KEYS[1])
return 1";

    // ARGV: 1=member, 2=onlyNew('1'/'0')
    public const string AddSetMember = @"
local t = redis.call('TYPE', KEYS[1])['ok']
if t == 'none' then
    if ARGV[2] == '0' then return -1 end
    redis.call('SADD', KEYS[1], ARGV[1])
    return 1
end
if t ~= 'set' then return -2 end
if ARGV[2] == '1' and redis.call('SISMEMBER', KEYS[1], ARGV[1]) == 1 then return -4 end
redis.call('SADD', KEYS[1], ARGV[1])
return 1";

    public const string RemoveSetMember = @"
local t = redis.call('TYPE', KEYS[1])['ok']
if t == 'none' then return -1 end
if t ~= 'set' then return -2 end
redis.call('SREM', KEYS[1], ARGV[1])
return 1";

    // ARGV: 1=member, 2=score, 3=onlyNew('1'/'0')
    public const string UpsertZSetMember = @"
local t = redis.call('TYPE', KEYS[1])['ok']
if t == 'none' then
    if ARGV[3] == '0' then return -1 end
    redis.call('ZADD', KEYS[1], tonumber(ARGV[2]), ARGV[1])
    return 1
end
if t ~= 'zset' then return -2 end
if ARGV[3] == '1' and redis.call('ZSCORE', KEYS[1], ARGV[1]) ~= false then return -4 end
redis.call('ZADD', KEYS[1], tonumber(ARGV[2]), ARGV[1])
return 1";

    public const string RemoveZSetMember = @"
local t = redis.call('TYPE', KEYS[1])['ok']
if t == 'none' then return -1 end
if t ~= 'zset' then return -2 end
redis.call('ZREM', KEYS[1], ARGV[1])
return 1";

    // ARGV: 1=kind, 2=ttl('0'无), 3=stringValue, 4..N=集合元素对或单值
    public const string CreateKeyAtomic = @"
if redis.call('EXISTS', KEYS[1]) == 1 then return 0 end
local kind = ARGV[1]
if kind == 'string' then
    redis.call('SET', KEYS[1], ARGV[3])
elseif kind == 'hash' then
    for i = 4, #ARGV, 2 do redis.call('HSET', KEYS[1], ARGV[i], ARGV[i + 1]) end
elseif kind == 'list' then
    for i = 4, #ARGV do redis.call('RPUSH', KEYS[1], ARGV[i]) end
elseif kind == 'set' then
    for i = 4, #ARGV do redis.call('SADD', KEYS[1], ARGV[i]) end
elseif kind == 'zset' then
    for i = 4, #ARGV, 2 do redis.call('ZADD', KEYS[1], tonumber(ARGV[i]), ARGV[i + 1]) end
else
    return -3
end
local ttl = tonumber(ARGV[2]) or 0
if ttl > 0 then redis.call('EXPIRE', KEYS[1], ttl) end
return 1";

    public const string DeleteCheckedKey = @"
if redis.call('EXISTS', KEYS[1]) == 0 then return -1 end
local u = redis.pcall('UNLINK', KEYS[1])
if type(u) == 'table' and u['err'] then return redis.call('DEL', KEYS[1]) end
return 1";
}