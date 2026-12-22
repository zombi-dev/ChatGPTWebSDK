const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const os = require('node:os');
const { spawnSync } = require('node:child_process');
const root = path.resolve(__dirname, '../..');
const read = name => fs.readFileSync(path.join(root, name), 'utf8').replace(/\r\n/g, '\n');
function scripts(workflow) {
  return [...workflow.matchAll(/          script: \|\n((?:            .*\n|\n)+)/g)].map(m => m[1].split('\n').map(l => l.startsWith('            ') ? l.slice(12) : l).join('\n').trim());
}
for (const [workflow, source, invocation] of [
  ['release.yml', 'release.cjs', 'await publishRelease({ github, context, core });'],
  ['monitor.yml', 'monitor-issue.cjs', 'await publishMonitorIssue({ github, context, core });']
]) test(`${workflow} executes the same tested publisher implementation`, () => {
  const implementation = read('tools/ci/' + source).split('// The module export')[0].trim();
  assert.equal(scripts(read('.github/workflows/' + workflow)).at(-1), implementation + '\n' + invocation);
});
test('Workflow synchronization accepts a Windows checkout without changing the tested publisher code', () => {
  const temporary = fs.mkdtempSync(path.join(os.tmpdir(), 'chatgptweb-workflows-'));
  try {
    for (const name of ['.github/workflows/release.yml', '.github/workflows/monitor.yml', 'tools/ci/release.cjs', 'tools/ci/monitor-issue.cjs']) {
      const filename = path.join(temporary, name);
      fs.mkdirSync(path.dirname(filename), { recursive: true });
      fs.writeFileSync(filename, read(name).replace(/\n/g, '\r\n'));
    }
    const result = spawnSync(process.execPath, [path.join(root, 'tools/ci/sync-workflows.mjs')], { cwd: temporary, encoding: 'utf8' });
    assert.equal(result.status, 0, result.stderr);
    for (const name of ['release.yml', 'monitor.yml'])
      assert.equal(fs.readFileSync(path.join(temporary, '.github/workflows', name), 'utf8'), read('.github/workflows/' + name));
  } finally { fs.rmSync(temporary, { recursive: true, force: true }); }
});
test('Privileged release workflow checks provenance before downloading and has no repository checkout or script execution', () => {
  const release = read('.github/workflows/release.yml'); assert(!release.includes('actions/checkout')); assert(!/^\s+run:/m.test(release));
  assert(release.indexOf('await verifyReleaseSource') < release.indexOf('actions/download-artifact'));
  assert(!release.includes('ref: ${{')); assert(release.includes('head_repository.full_name == github.repository'));
});
test('Post-release documentation can skip publishing without skipping tests or packaging', () => {
  const release = read('.github/workflows/release.yml');
  const condition = release.slice(release.indexOf('    if: >-'), release.indexOf('    runs-on:'));
  assert(condition.includes("github.event.workflow_run.conclusion == 'success' &&"));
  assert(condition.includes("github.event.workflow_run.head_branch == github.event.repository.default_branch &&"));
  assert(condition.trimEnd().endsWith("!contains(github.event.workflow_run.head_commit.message, '[skip release]')"));
  for (const name of ['tests', 'build']) assert(!read(`.github/workflows/${name}.yml`).includes('[skip release]'));
});
test('Build is reusable and follows every successful test matrix job', () => {
  const build = read('.github/workflows/build.yml'), tests = read('.github/workflows/tests.yml');
  assert(build.includes('workflow_call:')); assert(!build.includes('workflow_run')); assert(tests.includes('needs: tests')); assert(tests.includes('uses: ./.github/workflows/build.yml'));
  assert(tests.includes("github.event_name != 'pull_request'")); assert(!build.includes('contents: write'));
  assert(build.includes('name: release-common')); assert(!/playwright|Bundle-Browser/i.test(build));
  assert(build.indexOf('./build.ps1') < build.indexOf('actions/upload-artifact'));
});
test('Package checks compile the distributed example and real NuGet consumers', () => {
  const build = read('build.ps1'), verify = read('tools/Test-Distribution.ps1');
  assert(build.indexOf('Test-Distribution.ps1') > build.indexOf('CreateFromDirectory'));
  assert(verify.includes('QuickStart')); assert(verify.includes('PackageReference')); assert(verify.includes('Playwright'));
  assert(!read('ChatGPTWebSdk.sln').includes('ChatGPTWebSdk.Browser'));
});
test('All platform tests gate the real official SDK integration before packaging', () => {
  const gate = read('test.ps1');
  assert(gate.includes('dotnet test tests/ChatGPTWebSdk.Native.Tests/ChatGPTWebSdk.Native.Tests.csproj'));
  assert(gate.includes('native-tests.trx')); assert(gate.includes('passed -lt 26'));
  const project = read('src/ChatGPTWebSdk.Native/ChatGPTWebSdk.Native.csproj');
  assert(project.includes('<PackageReference Include="OpenAI" Version="2.14.0" />'));
  assert(!project.includes('ProjectReference Include="../ChatGPTWebSdk.OpenAI'));
});
test('The native integration package is required in local and privileged release assets', () => {
  const build = read('build.ps1'), release = read('tools/ci/release.cjs');
  assert(build.includes('dotnet pack src/ChatGPTWebSdk.Native/ChatGPTWebSdk.Native.csproj'));
  assert(build.includes("'ChatGPTWebSdk.OpenAI', 'ChatGPTWebSdk.Native'"));
  assert(release.includes("'ChatGPTWebSdk.OpenAI', 'ChatGPTWebSdk.Native'"));
});
test('Daily authenticated probe is limited to the default branch and its credential never reaches the publisher', () => {
  const monitor = read('.github/workflows/monitor.yml'); const publisher = monitor.slice(monitor.indexOf('  report:\n'));
  assert(monitor.includes('cron: "15 7 * * *"')); assert(monitor.includes('github.event.repository.default_branch')); assert(monitor.includes('--smoke-test'));
  assert(monitor.indexOf('./test.ps1') < monitor.indexOf('dotnet publish')); assert(monitor.includes('CHATGPT_WEB_MONITOR_AUTH'));
  assert(!/xvfb-run|--hybrid|playwright/i.test(monitor));
  assert(!publisher.includes('CHATGPT_WEB_AUTH')); assert(!publisher.includes('actions/checkout')); assert(publisher.includes('issues: write')); assert(publisher.includes('contents: none'));
});
test('Dependabot covers actions and NuGet, and the README delegates references', () => {
  const deps = read('.github/dependabot.yml'); assert(deps.includes('package-ecosystem: github-actions')); assert(deps.includes('package-ecosystem: nuget'));
  assert(!read('README.md').includes('## Sources')); assert(read('README.md').includes('docs/REFERENCES.md')); assert(read('SECURITY.md').includes('private vulnerability'));
});
test('The monitor uses the browser-free example and public HTTP baseline', () => {
  assert(read('examples/QuickStart/SmokeCheck.cs').includes('Mode = ChatGPTWebMode.ApiOnly'));
  assert(read('.github/workflows/monitor.yml').includes('--smoke-test --report'));
  assert.equal(JSON.parse(read('tools/monitor/baseline.json')).uiSource, 'public');
  assert(read('test.ps1').includes('passed -lt 1806'));
});
