import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { spawnSync } from 'node:child_process';
import test from 'node:test';

const root = process.cwd();
const versionGate = join(root, 'eng', 'Assert-NextPackageVersion.sh');

function runGate(candidateVersion, publishedVersions, extraArguments = []) {
  return spawnSync(
    'bash',
    [
      versionGate,
      '--package-id',
      'DanMarshall.FluentSpecifications',
      '--candidate-version',
      candidateVersion,
      '--published-versions-json',
      JSON.stringify(publishedVersions),
      ...extraArguments,
    ],
    { cwd: root, encoding: 'utf8' },
  );
}

test('the version gate accepts each immediate semantic-version transition', () => {
  for (const example of [
    { published: [], candidate: '1.0.0' },
    { published: ['1.0.0'], candidate: '1.0.1' },
    { published: ['1.0.0'], candidate: '1.1.0' },
    { published: ['1.0.0'], candidate: '2.0.0' },
    { published: ['1.0.0', '1.1.0'], candidate: '1.1.1' },
    { published: ['1.0.0', '1.1.0'], candidate: '2.0.0' },
    { published: ['1.0.0', '1.1.0', '2.0.0'], candidate: '3.0.0' },
    { published: ['2.0.0'], candidate: '3.0.0' },
    { published: ['2.0.0', '3.0.0'], candidate: '3.0.1' },
    { published: ['2.0.0', '3.0.0', '3.0.1'], candidate: '3.1.0' },
  ]) {
    const result = runGate(example.candidate, example.published);

    assert.equal(
      result.status,
      0,
      `${example.candidate} should be accepted:\n${result.stdout}${result.stderr}`,
    );
  }
});

test('the version gate supports coordinated first releases and rejects mutable retries', () => {
  const coordinatedFirst = runGate('2.0.0', [], [
    '--first-stable-version',
    '2.0.0',
  ]);
  const retry = runGate('2.0.0', ['2.0.0']);
  const forcedRetry = runGate('2.0.0', ['2.0.0'], ['--allow-already-published']);

  assert.equal(
    coordinatedFirst.status,
    0,
    `a new extension should join the current suite:\n${coordinatedFirst.stdout}${coordinatedFirst.stderr}`,
  );
  assert.notEqual(forcedRetry.status, 0, 'the gate must not offer a way around the check');
  assert.equal(retry.status, 1);
  assert.match(
    retry.stderr,
    /2\.0\.0 has already been published/,
    'a new workflow run must not rebuild an already-published package version',
  );
});

test('the resume flag accepts a published candidate only while it is the newest release', () => {
  const resume = '--resume-partial-release';
  const published = runGate('2.0.0', ['1.1.0', '2.0.0'], [resume]);
  const overtaken = runGate('2.0.0', ['2.0.0', '2.0.1'], [resume]);

  assert.equal(published.status, 0, `${published.stdout}${published.stderr}`);
  assert.match(published.stdout, /2\.0\.0 is already published/);
  assert.equal(overtaken.status, 1);
  assert.match(overtaken.stderr, /2\.0\.1 is newer/);
});

test('the resume flag changes nothing for a version that is not yet published', () => {
  for (const { published, candidate } of [
    { published: ['1.0.0'], candidate: '1.0.2' },
    { published: ['2.1.0'], candidate: '2.0.0' },
    { published: [], candidate: '2.0.0' },
    { published: ['1.0.0'], candidate: '2.0.0' },
  ]) {
    const plain = runGate(candidate, published);
    const resumed = runGate(candidate, published, ['--resume-partial-release']);

    assert.deepEqual(
      [resumed.status, resumed.stdout, resumed.stderr],
      [plain.status, plain.stdout, plain.stderr],
    );
  }
});

test('the version gate rejects duplicates, gaps, and non-release versions', () => {
  for (const example of [
    { published: ['1.0.0'], candidate: '1.0.0' },
    { published: ['1.0.0'], candidate: '1.0.2' },
    { published: ['1.0.0'], candidate: '1.2.0' },
    { published: ['1.0.0'], candidate: '2.1.0' },
    { published: ['1.0.0', '1.1.0'], candidate: '3.0.0' },
    { published: ['1.0.0'], candidate: '1.0.1-beta.1' },
  ]) {
    const result = runGate(example.candidate, example.published);

    assert.notEqual(result.status, 0, `${example.candidate} should be rejected`);
  }
});

test('network failures retain their original error instead of assuming an HTTP response', () => {
  const result = spawnSync(
    'bash',
    [
      versionGate,
      '--package-id',
      'DanMarshall.FluentSpecifications',
      '--candidate-version',
      '1.1.0',
      '--package-index-uri',
      'http://127.0.0.1:1/index.json',
    ],
    { cwd: root, encoding: 'utf8' },
  );
  const output = `${result.stdout}${result.stderr}`;

  assert.notEqual(result.status, 0, 'an unavailable package index must fail closed');
  assert.doesNotMatch(output, /property 'Response' cannot be found/i);
  assert.match(output, /connect|refused|request/i);
});

test('NuGet publication reads, verifies, and packs one coordinated suite before authentication', () => {
  const workflow = readFileSync(
    join(root, '.github', 'workflows', 'publish-nuget.yml'),
    'utf8',
  );
  const selectionStep = workflow.indexOf('Read the selected package version');
  const gateStep = workflow.indexOf('Verify every package version is publishable');
  const packStep = workflow.indexOf(
    'Pack package suite ${{ steps.package-version.outputs.version }}',
  );
  const authenticationStep = workflow.indexOf(
    'Authenticate to NuGet.org with trusted publishing',
  );

  assert.ok(selectionStep >= 0, 'the NuGet workflow must read the project version');
  assert.ok(gateStep >= 0, 'the NuGet workflow must run the semantic-version gate');
  assert.ok(selectionStep < gateStep, 'version selection must precede verification');
  assert.ok(gateStep < packStep, 'version verification must precede packing');
  assert.ok(gateStep < authenticationStep, 'version verification must precede OIDC');
  assert.match(workflow, /-getProperty:PackageVersion/);
  assert.match(workflow, /Assert-NextPackageVersion\.sh/);
  assert.match(workflow, /release_version:/);
  assert.match(workflow, /Pack-PackageSuite\.sh/);
  assert.equal(
    [...workflow.matchAll(/Assert-NextPackageVersion\.sh .*--resume-partial-release/g)].length,
    4,
    'every gate call must let a partially published release resume',
  );
  assert.ok(
    authenticationStep < workflow.indexOf('Publish-PackageSuite.sh'),
    'publication must use the credential from the authentication step',
  );
  assert.doesNotMatch(workflow, /\n\s+push:/);
  assert.doesNotMatch(workflow, /VERSION_PREFIX|BASE_COMMIT_COUNT|git rev-list/);
});
