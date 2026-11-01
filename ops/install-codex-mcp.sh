#!/bin/sh
# Run as the existing Pi dashboard/Codex user AFTER deploying the bridge-enabled application.
# Does not restart services or invoke any PC action. No credentials leave this machine.
set -eu
umask 077
root=/opt/homedashboard
codex="$HOME/.local/bin/codex"
test -f "$root/integrations/codex/xkworkstation_mcp.py"
test -x "$codex"
python3 - "$root" <<'PY'
import json, os, pathlib, shutil, stat, sys, time
root=pathlib.Path(sys.argv[1])
settings=root/'appsettings.json'
data=json.loads(settings.read_text(encoding='utf-8-sig'))
token=pathlib.Path(data.get('Orchestrator',{}).get('TokenFile','data/orchestrator.token'))
if not token.is_absolute(): token=root/token
info=token.stat()
assert info.st_uid == os.getuid() and not (stat.S_IMODE(info.st_mode) & 0o077), 'Credential must be owned by current user and private'
assert len(token.read_text(encoding='utf-8-sig').strip()) >= 16, 'Invalid credential'
stamp=time.strftime('%Y%m%d-%H%M%S')
backup=root/'data/codex-bridge-install-backups'/stamp
backup.mkdir(parents=True, mode=0o700)
os.chmod(backup.parent,0o700)
shutil.copy2(settings,backup/'appsettings.json')
config=pathlib.Path.home()/'.codex/config.toml'
if config.exists(): shutil.copy2(config,backup/'codex-config.toml')
agents=config.parent/'AGENTS.md'
if agents.exists(): shutil.copy2(agents,backup/'codex-AGENTS.md')
data.setdefault('CodexBridge',{})['Enabled']=True
temp=settings.with_suffix('.codex-new')
temp.write_text(json.dumps(data,ensure_ascii=False,indent=2)+'\n',encoding='utf-8')
os.chmod(temp,stat.S_IMODE(settings.stat().st_mode))
os.replace(temp,settings)
heading='## XKWorkstation tools on this Raspberry Pi'
existing=agents.read_text(encoding='utf-8') if agents.exists() else ''
if heading not in existing:
 agents.write_text(existing+'\n'+heading+'\nUse the xkworkstation MCP tools for PC power control and registered project/agent status. They call the existing authenticated dashboard services. Do not improvise SSH/PowerShell replacements when a tool is blocked or unavailable. Reuse the same requestId on retries; never repeat an uncertain power action with a new ID. Existing application approvals and maintenance locks still apply. These tools do not provide Windows filesystem access or bidirectional Codex chat messaging.\n',encoding='utf-8')
 os.chmod(agents,0o600)
print('Integration configuration prepared; private backups:',backup)
PY
"$codex" mcp add xkworkstation -- /usr/bin/python3 /opt/homedashboard/integrations/codex/xkworkstation_mcp.py
chmod 600 "$HOME/.codex/config.toml"
printf '%s\n' 'MCP registered for new Pi Codex sessions. Restart xkworkstation once to activate the private bridge.'
