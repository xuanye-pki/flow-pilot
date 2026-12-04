import { execFileSync } from 'node:child_process';
import { dirname, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const scriptDir = dirname(fileURLToPath(import.meta.url));
const webRoot = resolve(scriptDir, '..');
const serverProject = resolve(webRoot, '../../src/Hosts/FlowPilot.Server/FlowPilot.Server.csproj');
const outputPath = resolve(webRoot, 'contracts/openapi.json');

execFileSync(
  'dotnet',
  ['run', '--project', serverProject, '--no-launch-profile', '--', '--export-openapi', outputPath],
  { cwd: webRoot, stdio: 'inherit' },
);
