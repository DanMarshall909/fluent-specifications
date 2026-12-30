import assert from 'node:assert/strict';
import { execFileSync, spawnSync } from 'node:child_process';
import {
  copyFileSync,
  existsSync,
  mkdirSync,
  mkdtempSync,
  readFileSync,
  rmSync,
  writeFileSync,
} from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
import test from 'node:test';

const root = process.cwd();
const launcher = 'eng/Invoke-BashScript.ps1';
const publishedVersionsVariable = 'FSPEC_PUBLISHED_VERSIONS_JSON';

// Every wrapper, the parameters to hand it, and the arguments bash must receive.
const wrappers = [
  {
    wrapper: 'publish.ps1',
    parameters: [],
    expected: [],
  },
  {
    wrapper: 'eng/Pack-PackageSuite.ps1',
    parameters: ['-Configuration', 'De bug', '-OutputPath', 'out dir/"quoted"', '-NoRestore'],
    expected: ['--configuration', 'De bug', '--output-path', 'out dir/"quoted"', '--no-restore'],
  },
  {
    wrapper: 'eng/Publish-PackageSuite.ps1',
    parameters: [
      '-Version', '2.0.0',
      '-PackagesPath', 'out dir/"quoted"',
      '-Source', 'http://example.invalid/index.json',
      '-PackageBaseUri', 'http://example.invalid/a b',
    ],
    expected: [
      '--version', '2.0.0',
      '--packages-path', 'out dir/"quoted"',
      '--source', 'http://example.invalid/index.json',
      '--package-base-uri', 'http://example.invalid/a b',
    ],
  },
  {
    wrapper: 'eng/Assert-NextPackageVersion.ps1',
    parameters: [
      '-PackageId', 'My "quoted" package',
      '-CandidateVersion', '2.0.0',
      '-FirstStableVersion', '1.0.0',
      '-PublishedVersionsJson', '["1.0.0", "1.1.0"]',
      '-PackageIndexUri', 'http://example.invalid/a b.json',
      '-ResumePartialRelease',
    ],
    expected: [
      '--package-id', 'My "quoted" package',
      '--candidate-version', '2.0.0',
      '--first-stable-version', '1.0.0',
      '--published-versions-json-env', publishedVersionsVariable,
      '--package-index-uri', 'http://example.invalid/a b.json',
      '--resume-partial-release',
    ],
    publishedVersions: '["1.0.0", "1.1.0"]',
  },
];

const pwshAvailable = spawnSync('pwsh', ['-NoProfile', '-Command', 'exit 0']).status === 0;
const whenPwsh = pwshAvailable
  ? {}
  : { skip: 'pwsh is not on PATH, so the PowerShell wrappers cannot be executed' };

function trackedFiles(pattern) {
  return execFileSync('git', ['ls-files', '--cached', '--others', '--exclude-standard', pattern], {
    cwd: root,
    encoding: 'utf8',
  }).split(/\r?\n/).filter(Boolean);
}

function code(path) {
  return readFileSync(join(root, path), 'utf8').replace(/^\s*#.*$/gm, '').replaceAll('[switch]', '');
}

function runPwsh(script, parameters, options = {}) {
  return spawnSync('pwsh', ['-NoProfile', '-File', script, ...parameters], {
    cwd: root,
    encoding: 'utf8',
    ...options,
  });
}

// Copies a wrapper beside a stand-in bash script that reports what it was given.
function withStub(wrapper, action) {
  const directory = mkdtempSync(join(tmpdir(), 'fspec wrapper '));
  try {
    mkdirSync(join(directory, 'eng'));
    copyFileSync(join(root, launcher), join(directory, launcher));
    copyFileSync(join(root, wrapper), join(directory, wrapper));
    writeFileSync(
      join(directory, wrapper.replace(/\.ps1$/, '.sh')),
      [
        '#!/usr/bin/env bash',
        'for argument in "$@"; do printf \'arg:%s\\n\' "$argument"; done',
        `printf 'env:%s\\n' "\${${publishedVersionsVariable}:-}"`,
        "echo 'to stderr' >&2",
        'exit "${STUB_EXIT_CODE:-0}"',
        '',
      ].join('\n'),
    );
    action(join(directory, wrapper));
  } finally {
    rmSync(directory, { recursive: true, force: true });
  }
}

test('every bash script has a PowerShell wrapper that holds no logic of its own', () => {
  const scripts = trackedFiles('*.sh').sort();
  const powershell = trackedFiles('*.ps1').filter(path => path !== launcher).sort();

  assert.deepEqual(powershell.map(path => path.replace(/\.ps1$/, '.sh')), scripts);
  assert.deepEqual(powershell, wrappers.map(({ wrapper }) => wrapper).sort());
  for (const wrapper of powershell) {
    const source = code(wrapper);
    const script = `${wrapper.split('/').at(-1).replace(/\.ps1$/, '')}.sh`;

    assert.ok(existsSync(join(root, dirname(wrapper), script)));
    assert.match(source, /Invoke-BashScript\.ps1/, `${wrapper} must use the shared launcher`);
    assert.ok(source.includes(`'${script}'`), `${wrapper} must forward to ${script}`);
    assert.match(source, /exit \$LASTEXITCODE/, `${wrapper} must return the bash exit code`);
    assert.doesNotMatch(
      source,
      /\b(dotnet|git|npm|curl|foreach|while|switch|throw|Invoke-RestMethod|ConvertFrom-Json|Copy-Item|Remove-Item|New-Item)\b/i,
      `${wrapper} must leave the logic to ${script}`,
    );
  }
});

for (const { wrapper, parameters, expected, publishedVersions = '' } of wrappers) {
  test(`${wrapper} forwards arguments, output, and exit codes`, whenPwsh, () => {
    withStub(wrapper, (path) => {
      for (const exitCode of [0, 7]) {
        const result = runPwsh(path, parameters, {
          env: { ...process.env, STUB_EXIT_CODE: String(exitCode) },
        });

        assert.equal(result.status, exitCode, `${result.stdout}${result.stderr}`);
        assert.deepEqual(
          result.stdout.split(/\r?\n/).filter(Boolean),
          [...expected.map(argument => `arg:${argument}`), `env:${publishedVersions}`],
        );
        assert.match(result.stderr, /to stderr/);
      }
    });
  });
}

test('the version-gate wrapper reaches the real bash gate', whenPwsh, () => {
  const gate = join(root, 'eng', 'Assert-NextPackageVersion.ps1');
  const parameters = (candidate) => [
    '-PackageId', 'My "quoted" package',
    '-CandidateVersion', candidate,
    '-PublishedVersionsJson', '["1.0.0", "1.1.0"]',
  ];

  const accepted = runPwsh(gate, parameters('2.0.0'));
  const rejected = runPwsh(gate, parameters('1.1.0'));

  assert.equal(accepted.status, 0, `${accepted.stdout}${accepted.stderr}`);
  assert.match(accepted.stdout, /Verified My "quoted" package 2\.0\.0 as the next release after 1\.1\.0\./);
  assert.equal(rejected.status, 1);
  assert.match(rejected.stderr, /My "quoted" package 1\.1\.0 has already been published\./);
});

test('the version-gate wrapper leaves the environment of its caller unchanged', whenPwsh, () => {
  withStub('eng/Assert-NextPackageVersion.ps1', (path) => {
    for (const previous of [undefined, 'set by the caller']) {
      for (const exitCode of [0, 7]) {
        const env = { ...process.env, STUB_EXIT_CODE: String(exitCode) };
        delete env[publishedVersionsVariable];
        if (previous !== undefined) env[publishedVersionsVariable] = previous;
        const command = [
          `& '${path}' -PackageId p -CandidateVersion 2.0.0 -PublishedVersionsJson '["1.0.0"]' 2>$null`,
          `"exit:$LASTEXITCODE"`,
          `"exists:$(Test-Path Env:${publishedVersionsVariable})"`,
          `"after:$env:${publishedVersionsVariable}"`,
        ].join('; ');

        const result = spawnSync('pwsh', ['-NoProfile', '-Command', command], {
          cwd: root,
          encoding: 'utf8',
          env,
        });
        const lines = result.stdout.split(/\r?\n/);

        assert.ok(lines.includes('env:["1.0.0"]'), `bash must receive the versions:\n${result.stdout}`);
        assert.ok(lines.includes(`exit:${exitCode}`), result.stdout);
        assert.ok(lines.includes(`exists:${previous === undefined ? 'False' : 'True'}`), result.stdout);
        assert.ok(lines.includes(`after:${previous ?? ''}`), result.stdout);
      }
    }
  });
});

test('a wrapper fails with an actionable message when bash is missing', whenPwsh, () => {
  const emptyPath = mkdtempSync(join(tmpdir(), 'fspec-no-bash-'));
  try {
    // The absolute executable is needed because PATH no longer leads to pwsh either.
    const executable = execFileSync(
      'pwsh',
      ['-NoProfile', '-Command', '(Get-Process -Id $PID).Path'],
      { encoding: 'utf8' },
    ).trim();
    const result = spawnSync(
      executable,
      ['-NoProfile', '-File', join(root, launcher), '-ScriptPath', 'ignored.sh'],
      { encoding: 'utf8', env: { ...process.env, PATH: emptyPath } },
    );

    assert.equal(result.status, 1, `${result.stdout}${result.stderr}`);
    assert.match(result.stderr, /bash was not found/);
  } finally {
    rmSync(emptyPath, { recursive: true, force: true });
  }
});
