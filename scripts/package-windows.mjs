import {execFileSync} from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import esbuild from 'esbuild';

const rootDir = path.resolve(import.meta.dirname, '..');
const distClientDir = path.join(rootDir, 'dist');
const pkgOutDir = path.join(rootDir, 'dist-win');

const MIME_TYPES = {
  '.html': 'text/html; charset=utf-8',
  '.js': 'application/javascript; charset=utf-8',
  '.css': 'text/css; charset=utf-8',
  '.json': 'application/json; charset=utf-8',
  '.svg': 'image/svg+xml',
  '.png': 'image/png',
  '.jpg': 'image/jpeg',
  '.ico': 'image/x-icon',
};

function collectFiles(dir, prefix = '') {
  const results = {};
  for (const entry of fs.readdirSync(dir, {withFileTypes: true})) {
    const full = path.join(dir, entry.name);
    const urlPath = `${prefix}/${entry.name}`;
    if (entry.isDirectory()) {
      Object.assign(results, collectFiles(full, urlPath));
    } else if (entry.isFile()) {
      const ext = path.extname(entry.name).toLowerCase();
      results[urlPath] = {
        mimeType: MIME_TYPES[ext] ?? 'application/octet-stream',
        base64: fs.readFileSync(full).toString('base64'),
      };
    }
  }
  return results;
}

fs.rmSync(pkgOutDir, {recursive: true, force: true});
fs.mkdirSync(pkgOutDir, {recursive: true});

console.log('1. Building React + Vite frontend...');
execFileSync('npx', ['vite', 'build'], {cwd: rootDir, stdio: 'inherit'});

console.log('2. Embedding built frontend assets into single bundle...');
const embeddedAssets = collectFiles(distClientDir);
const generatedEntryPath = path.join(pkgOutDir, 'entry-embedded.ts');
fs.writeFileSync(
  generatedEntryPath,
  [
    `import {registerEmbeddedAssets} from '../src/DevDoctor.App/localServer.ts';`,
    `import {runCli} from '../src/DevDoctor.Cli/cliRunner.ts';`,
    `registerEmbeddedAssets(${JSON.stringify(embeddedAssets)});`,
    `runCli(process.argv)`,
    `  .then((code) => { process.exitCode = code; })`,
    `  .catch((err) => { console.error(err); process.exitCode = 1; });`,
  ].join('\n'),
  'utf8',
);

const bundlePath = path.join(pkgOutDir, 'devdoctor.cjs');
await esbuild.build({
  entryPoints: [generatedEntryPath],
  bundle: true,
  platform: 'node',
  target: 'node22',
  format: 'cjs',
  outfile: bundlePath,
  external: ['node:sqlite'],
  banner: {
    js: '/* Dev Doctor Standalone Bundle */',
  },
});
fs.rmSync(generatedEntryPath, {force: true});

console.log('3. Generating Node.js Single Executable Application (SEA) prep blob...');
const seaConfigPath = path.join(pkgOutDir, 'sea-config.json');
const seaBlobPath = path.join(pkgOutDir, 'sea-prep.blob');
fs.writeFileSync(
  seaConfigPath,
  JSON.stringify(
    {
      main: 'devdoctor.cjs',
      output: 'sea-prep.blob',
      disableExperimentalSEAWarning: true,
      useSnapshot: false,
      useCodeCache: false,
    },
    null,
    2,
  ),
  'utf8',
);

execFileSync(process.execPath, ['--experimental-sea-config', seaConfigPath], {
  cwd: pkgOutDir,
  stdio: 'inherit',
});

console.log('4. Writing Windows .bat launcher and .exe injector script...');
fs.writeFileSync(
  path.join(pkgOutDir, 'devdoctor.bat'),
  [
    '@echo off',
    'setlocal',
    'set "SCRIPT_DIR=%~dp0"',
    'if exist "%SCRIPT_DIR%devdoctor.exe" (',
    '  "%SCRIPT_DIR%devdoctor.exe" %*',
    ') else (',
    '  node "%SCRIPT_DIR%devdoctor.cjs" %*',
    ')',
  ].join('\r\n') + '\r\n',
  'utf8',
);

fs.writeFileSync(
  path.join(pkgOutDir, 'build-exe.bat'),
  [
    '@echo off',
    'setlocal',
    'REM Builds self-contained devdoctor.exe on Windows using Node.js 22+ and postject',
    'copy /Y "%ProgramFiles%\\nodejs\\node.exe" "%~dp0devdoctor.exe"',
    'npx postject "%~dp0devdoctor.exe" NODE_SEA_BLOB "%~dp0sea-prep.blob" --sentinel-fuse NODE_SEA_FUSE_fce680ab2cc467b6e072b8b5df1996b2',
    'echo Created devdoctor.exe',
  ].join('\r\n') + '\r\n',
  'utf8',
);

console.log(`Packaged standalone bundle, SEA blob, and .bat launchers in ${pkgOutDir}`);
