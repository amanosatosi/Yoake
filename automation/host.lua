-- Yoake's private native-host adapter. The public surface targets Aegisub 3.2.2.
-- The managed host never evaluates or marshals raw Lua tables or Lua pointers.
local transport, compile = __yoake_transport, loadstring
local diagnostic_clock = __yoake_clock
__yoake_clock = nil
local profile
local moon_location = __yoake_moon_location
__yoake_moon_location = nil
local moon_sources = {}
__yoake_transport = nil
local function quote(s)
  return '"' .. s:gsub('[%z\1-\31\\"]', function(c)
    if c == '\\' then return '\\\\' end
    if c == '"' then return '\\"' end
    return string.format('\\u%04x', c:byte())
  end) .. '"'
end
local function json(v, visited)
  local t = type(v)
  if t == 'nil' then return 'null' end
  if t == 'boolean' then return v and 'true' or 'false' end
  if t == 'number' then
    if v ~= v or v == math.huge or v == -math.huge then error('Non-finite host argument', 3) end
    return tostring(v)
  end
  if t == 'string' then return quote(v) end
  if t ~= 'table' then error('Unsupported host argument: '..t, 3) end
  visited = visited or {}
  if visited[v] then error('Cyclic host argument', 3) end
  visited[v] = true
  local parts = {}
  for k, value in pairs(v) do
    if type(k) ~= 'string' and type(k) ~= 'number' then error('Unsupported host table key', 3) end
    parts[#parts+1] = quote(tostring(k)) .. ':' .. json(value, visited)
  end
  visited[v] = nil
  return '{' .. table.concat(parts, ',') .. '}'
end
local function receive(ok, ...)
  if not ok then error((...), 2) end
  return ...
end
local function measured_receive(started, ...)
  profile.transport = profile.transport + diagnostic_clock() - started
  profile.calls = profile.calls + 1
  return receive(...)
end
-- Keep the previous request path available for A/B benchmarks. Only the
-- subtitle/metrics hot path changes; dialogs and loading retain JSON.
local binary_requests = os.getenv('YOAKE_AUTOMATION_JSON_REQUESTS') ~= '1'
local binary_ops = {subs_write=true, subs_append=true, subs_insert=true,
  subs_delete=true, subs_deleterange=true, undo_point=true, karaoke=true,
  text_extents=true, progress=true, log=true, is_cancelled=true}
local function host(op, ...)
  if binary_requests then
    if op == 'subs_count' or op == 'subs_read' then
      local code = op == 'subs_count' and 0 or 1
      if not profile then return receive(transport(code, ...)) end
      return measured_receive(diagnostic_clock(), transport(code, ...))
    end
    if binary_ops[op] then
      local args = {n=select('#', ...), ...}
      if not profile then return receive(transport(op, args)) end
      return measured_receive(diagnostic_clock(), transport(op, args))
    end
  end
  local args = {n=select('#', ...), ...}
  local started = profile and diagnostic_clock()
  local request = json({op=op, args=args})
  if not profile then return receive(transport(request)) end
  profile.json = profile.json + diagnostic_clock() - started
  return measured_receive(diagnostic_clock(), transport(request))
end

dofile, loadfile = nil, nil
if jit then jit.on = function() end end -- retain cancellable interpreter hooks
-- The exact release's LuaJIT 2.0.3 luaconf.h enables LUA_COMPAT_MOD/GFIND.
-- Maintained LuaJIT 2.1 omits these deprecated 5.1 aliases by default.
math.mod = math.mod or math.fmod
string.gfind = string.gfind or string.gmatch
local block_dependency, measure_loading, modern = host('load_options')
local load_profile = measure_loading and {parse=0, modules=0} or nil
local original_require, loading_require = require
if block_dependency or load_profile then
  local protected = pcall
  loading_require = function(name)
    if block_dependency and type(name) == 'string'
      and ('.'..name:lower():gsub('[/\\]', '.')..'.'):find('.dependencycontrol.', 1, true) then
      host('guard_dependency', name)
    end
    if not load_profile then return original_require(name) end
    local started = diagnostic_clock()
    local ok, value = protected(original_require, name)
    load_profile.modules = load_profile.modules + diagnostic_clock() - started
    if not ok then error(value, 2) end
    return value
  end
  require = loading_require
end
function __yoake_finish_initialization()
  block_dependency = false
  if load_profile then host('load_profile', load_profile) end
  load_profile = nil
  if require == loading_require then require = original_require end
  __yoake_finish_initialization = nil
end

local function load_source(path)
  local text = host('read_file', path)
  local started = load_profile and diagnostic_clock()
  local fn, err
  if path:lower():sub(-5) == '.moon' then
    moon_sources['@'..path] = text
    moon_location(true)
    fn, err = require('moonscript').loadstring(text, '@'..path)
    if not fn and path:lower():match('[/\\]trimhandler%.moon$') and
       text:find('"#{(.-)}"', 1, true) then
      err = err .. '\nThis TrimHandler uses a double-quoted interpolation expression for a literal token pattern. Aegisub-Motion v1.1.1 and later use a literal pattern.'
    end
  else
    fn, err = compile(text, '@'..path)
  end
  if load_profile then load_profile.parse = load_profile.parse + diagnostic_clock() - started end
  return fn, err
end
function include(name)
  local path = host('include_path', name)
  local fn, err = load_source(path)
  if not fn then error('Error loading Lua include "'..name..'":\n'..err, 2) end
  return fn()
end
package.path = host('package_path')
local ffi = original_require('ffi')
if ffi.os == 'Windows' then
  package.cpath = host('package_cpath')
  local ffi_load, loadlib = ffi.load, package.loadlib
  package.loadlib = function(name, symbol)
    local ok, path = pcall(host, 'native_library', name, package.cpath, false)
    if not ok then return nil, path, 'open' end
    if not path then return nil, 'Native Automation library not found: '..name, 'open' end
    return loadlib(path, symbol)
  end
  ffi.load = function(name, global)
    local path = host('native_library', name, package.cpath, false)
    if not path then error('Native Automation library not found: '..name, 2) end
    return ffi_load(path, global)
  end
  local function c_loader(name, root)
    local library = root and name:match('^([^.]+)%.') or not root and name
    if not library then return end
    local path = host('native_library', library, package.cpath, true)
    if not path then return "\n\tno native Automation library '"..library.."'" end
    local symbol = 'luaopen_' .. (name:match('^[^-]*%-(.*)$') or name):gsub('%.', '_')
    local loader, err, where = loadlib(path, symbol)
    if not loader then
      if root and where == 'init' then return '\n\t'..err end
      error(err, 2)
    end
    return loader
  end
  package.loaders[3] = function(name) return c_loader(name, false) end
  package.loaders[4] = function(name) return c_loader(name, true) end
end
package.loaders[2] = function(name)
  local path = host('module_path', name, package.path)
  if not path then return "\n\tno Automation module '"..name.."'" end
  local fn, err = load_source(path)
  if not fn then error('Error loading Lua module "'..path..'":\n'..err, 2) end
  return fn
end

local features = {}
-- Appearance registration is optional for Aegisub scripts and is collected
-- during master-script load. Only bounded plain data crosses the bridge.
do
  local protected, next_entry, value_type = pcall, next, type
  local function register(scope, name, style)
    local entries, bytes, seen = 0, 0, {}
    local function copy(value, depth)
      local kind = value_type(value)
      if kind == 'string' then
        bytes = bytes + #value
        if bytes > 65536 then error('Appearance exceeds 64 KiB') end
        return value
      end
      if kind == 'number' or kind == 'boolean' then return value end
      if kind ~= 'table' or depth > 12 or seen[value] then error('Appearance must contain plain acyclic data') end
      seen[value] = true
      local result = {}
      for key, member in next_entry, value do
        entries = entries + 1
        if entries > 2048 then error('Appearance exceeds 2,048 fields') end
        if value_type(key) ~= 'string' and value_type(key) ~= 'number' then error('Invalid appearance field name') end
        result[copy(key, depth + 1)] = copy(member, depth + 1)
      end
      seen[value] = nil
      return result
    end
    local ok, result = protected(function()
      if value_type(name) ~= 'string' or #name > 512 then error('Invalid appearance scope name') end
      return host('appearance_set', scope, name, copy(style, 0))
    end)
    if not ok then protected(host, 'appearance_error', tostring(result)) end
    return ok and result == true
  end
  yoake = {menu = {
    set_style = function(style) return register('script', '', style) end,
    set_macro_style = function(name, style) return register('macro', name, style) end,
    set_submenu_style = function(name, style) return register('submenu', name, style) end
  }}
end
aegisub = {lua_automation_version=4}
if modern then aegisub.version = {major=3, minor=5, patch=1, string='3.5.1 (Yoake Automation)'} end
local function feature(name, help, run, validate, active, filter, priority)
  if type(name) ~= 'string' and type(name) ~= 'number' then error('Feature name must be a string', 3) end
  if type(run) ~= 'function' then error('The processing function must be a function', 3) end
  local i = #features+1
  features[i] = {run=run, validate=not filter and validate or nil,
    config=filter and validate or nil, isactive=active, filter=filter}
  host(filter and 'register_filter' or 'register_macro', i, tostring(name), tostring(help or ''),
    type(validate)=='function', type(active)=='function', priority or 0)
end
function aegisub.register_macro(name, help, run, validate, active)
  feature(name, help, run, validate, active, false)
end
function aegisub.register_filter(name, help, priority, run, config)
  feature(name, help, run, config, nil, true, tonumber(priority) or 0)
end
local script_cancelled = false
function aegisub.cancel() script_cancelled = true; error('Automation execution cancelled', 0) end
local function number_argument(value)
  if type(value)=='string' then return tonumber(value) or value end
  return value
end
for _,name in ipairs({'text_extents','frame_from_ms','ms_from_frame','video_size','keyframes',
  'decode_path','file_name','gettext','project_properties'}) do
  local operation = name
  if operation=='frame_from_ms' or operation=='ms_from_frame' then
    aegisub[operation] = function(value) return host(operation, number_argument(value)) end
  else aegisub[operation] = function(...) return host(operation, ...) end end
end
function aegisub.__init_clipboard()
  return {get=function() return host('clipboard_get') end, set=function(s) return host('clipboard_set',s) end}
end

local alive, generation, provenance = false, 0, setmetatable({}, {__mode='k'})
local subtitle_views = setmetatable({}, {__mode='k'})
local table_ipairs = ipairs
function ipairs(value)
  if subtitle_views[value] then return getmetatable(value).__ipairs() end
  return table_ipairs(value)
end
-- AssEntry conversion ignores authoring helpers (kara, styleref, cyclic script
-- data). Only transmit the documented fields, just as LuaToAssEntry reads them.
local line_fields = {}
local numeric_fields = {}
for name in ('layer start_time end_time margin_l margin_r margin_t margin_b fontsize scale_x scale_y spacing angle borderstyle outline shadow align encoding relative_to'):gmatch('%S+') do
  numeric_fields[name] = true
end
for name in ('class raw section key value comment layer start_time end_time style actor margin_l margin_r margin_t margin_b effect text extra name fontname fontsize color1 color2 color3 color4 bold italic underline strikeout scale_x scale_y spacing angle borderstyle outline shadow align encoding relative_to'):gmatch('%S+') do
  line_fields[name] = true
end
-- Extradata may contain arbitrary bytes (e.g. luabins). Hex only this field
-- across the UTF-8 JSON bridge; scripts still see ordinary Lua strings.
local function extra_hex(s)
  return (s:gsub('.',function(c) return string.format('%02X',string.byte(c)) end))
end
local function extra_unhex(s)
  return (s:gsub('..',function(c) return string.char(tonumber(c,16)) end))
end
local function line_argument(line)
  if type(line) ~= 'table' then return line end
  local fields = {}
  for key in pairs(line_fields) do
    fields[key] = numeric_fields[key] and number_argument(line[key]) or line[key]
  end
  if type(fields.extra)=='table' then
    local encoded={}
    for k,v in pairs(fields.extra) do
      if type(k)=='string' then
        encoded[extra_hex(k)]=extra_hex((type(v)=='string' or type(v)=='number') and tostring(v) or '')
      end
    end
    fields.extra=encoded
  end
  return fields
end
aegisub.text_extents = function(style,text) return host('text_extents',line_argument(style),text) end
local function check(current) if not alive or current ~= generation then error('Subtitles object is no longer valid', 3) end end
local function write(i,line,current)
  check(current)
  return host('subs_write',number_argument(i),line_argument(line),line and provenance[line])
end
local function subtitles()
  local current = generation
  local function valid() check(current) end
  local subs = newproxy(true)
  subtitle_views[subs] = true
  local mt = getmetatable(subs)
  mt.__len = function() valid(); return host('subs_count') end
  mt.__index = function(_,key)
    valid()
    if type(key)=='number' then
      local line, id = host('subs_read',key)
      if type(line.extra)=='table' then
        local decoded={}
        for k,v in pairs(line.extra) do decoded[extra_unhex(k)]=extra_unhex(v) end
        line.extra=decoded
      end
      provenance[line] = id
      return line
    end
    if key=='n' then return host('subs_count') end
    if key=='script_resolution' then return function() valid(); return host('subs_script_resolution') end end
    if key=='delete' then return function(...)
      valid(); local values={n=select('#',...),...}
      if type(values[1])=='table' then
        local indexes={}; for k,v in pairs(values[1]) do indexes[k]=number_argument(v) end
        return host('subs_delete',indexes)
      end
      for i=1,values.n do values[i]=number_argument(values[i]) end
      return host('subs_delete',unpack(values,1,values.n))
    end end
    if key=='deleterange' then return function(a,b) valid(); return host('subs_deleterange',number_argument(a),number_argument(b)) end end
    if key=='append' or key=='insert' then
      return function(...)
        valid()
        local values = {n=select('#',...),...}
        if key=='insert' then values[1]=number_argument(values[1]) end
        local ids = {}
        for i=1,values.n do
          if type(values[i])=='table' then ids[i]=provenance[values[i]]; values[i]=line_argument(values[i]) end
        end
        return host('subs_'..key,values,ids)
      end
    end
    error('Invalid indexing in Subtitle File object: '..tostring(key),2)
  end
  mt.__newindex = function(_,i,line) write(i,line,current) end
  mt.__ipairs = function()
    valid()
    local function next_line(_,i)
      i=i+1
      if i > #subs then return nil end
      return i,subs[i]
    end
    return next_line,nil,0
  end
  return subs
end

local trace_level = 3
local function log(...)
  local args={...}; local level=3
  if type(args[1])=='number' then
    level = args[1] >= 0 and math.floor(args[1]) or math.ceil(args[1])
    -- Match LuaDebugOut: suppressed traces do not format, cross the bridge or
    -- open the centralized log file. Templater emits many level-5 messages.
    if level > trace_level then return end
    table.remove(args,1)
  end
  local text = #args>1 and string.format(unpack(args)) or tostring(args[1] or '')
  return host('log',text,level)
end
local function script_traceback(message)
  local lines = {tostring(message), 'stack traceback:'}
  local tables = package.loaded['moonscript.line_tables'] or {}
  local seen = {}
  for level=2,200 do
    local info=debug.getinfo(level,'Sln')
    if not info then break end
    if info.what=='C' then
      lines[#lines+1]='\t[C]: '..(info.name and "in function '"..info.name.."'" or 'native call')
    else
      local line=info.currentline
      local source=info.source
      seen[source] = true
      local original=moon_sources[source]
      local positions=tables[source]
      local position=positions and positions[line]
      -- Compiler bookkeeping lines can have no direct entry. The bundled
      -- MoonScript error mapper searches backward to the owning statement.
      if original and positions and not position then
        for generated=line-1,0,-1 do
          if positions[generated] then position=positions[generated]; break end
        end
      end
      if original and position then
        local _,count=original:sub(1,position):gsub('\n','\n'); line=count+1
      end
      lines[#lines+1]='\t'..source:gsub('^@','')..':'..line..': '..(info.name and "in function '"..info.name.."'" or 'in script')
    end
  end
  local source,line = moon_location()
  if source and not seen[source] then
    local original,positions = moon_sources[source],tables[source]
    local position = positions and positions[line]
    if original and positions and not position then
      for generated=line-1,0,-1 do
        if positions[generated] then position=positions[generated]; break end
      end
    end
    if original and position then
      local _,count=original:sub(1,position):gsub('\n','\n'); line=count+1
    end
    lines[#lines+1]='\t'..source:gsub('^@','')..':'..line..': last MoonScript call site'
  end
  return table.concat(lines,'\n')
end
function __yoake_invoke(index, method, settings, diagnostics, trace)
  trace_level = tonumber(trace) or 3
  profile = diagnostics and {json=0,transport=0,compile=0,calls=0,compilations=0} or nil
  moon_location(false)
  script_cancelled = false
  generation = generation + 1
  provenance = setmetatable({}, {__mode='k'})
  alive = true
  local current = generation
  local feature = assert(features[index], 'Unknown Automation feature')
  local processing = method=='run'
  aegisub.set_undo_point = not feature.filter and processing and function(name) check(current); return host('undo_point',name) end or nil
  aegisub.parse_karaoke_data = function(line) check(current); return host('karaoke',line_argument(line)) end
  aegisub.progress = processing and {
    set=function(p) check(current); return host('progress',tonumber(p) or 0) end,
    task=function(t) check(current); return host('progress',nil,t) end,
    title=function(t) check(current); return host('progress',nil,nil,t) end,
    is_cancelled=function() check(current); return host('is_cancelled') end
  } or nil
  aegisub.log, aegisub.debug = log,processing and {out=log} or nil
  aegisub.dialog = processing and not feature.filter and {
    display=function(...) check(current); return host('dialog',...) end,
    open=function(...) check(current); return host('file_dialog_open',...) end,
    save=function(...) check(current); return host('file_dialog_save',...) end
  } or nil
  local selected, active = host('selection')
  local fn = feature[method]
  local ok,a,b = xpcall(function()
    if feature.filter then return fn(subtitles(),settings or {}) end
    return fn(subtitles(),selected,active)
  end,script_traceback)
  alive=false
  if profile then
    local completed = profile; profile = nil
    host('diagnostics', completed)
  end
  aegisub.progress, aegisub.debug, aegisub.dialog = nil,nil,nil
  if script_cancelled then return json({cancelled=true}) end
  if not ok then error(a,0) end
  if processing and not feature.filter then
    if type(a)=='table' then
      local selected={}
      for _,value in pairs(a) do
        local number=(type(value)=='string' or type(value)=='number') and tonumber(value)
        if number then selected[#selected+1]=number end
      end
      a=selected
    else a=nil end
    b=(type(b)=='string' or type(b)=='number') and tonumber(b) or nil
  end
  return json({first=a,second=b})
end
function __yoake_metadata()
  if tonumber(version)==3 then error('Automation 3 is no longer supported') end
  return json({name=script_name,description=script_description,author=script_author,version=script_version,
    namespace=type(script_namespace)=='string' and script_namespace or nil})
end
