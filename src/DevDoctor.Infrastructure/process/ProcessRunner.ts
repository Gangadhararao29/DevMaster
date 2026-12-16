import {spawn} from 'node:child_process';
import type {
  IProcessRunner,
  ProcessRunRequest,
  ProcessRunResult,
} from '../../DevDoctor.Core/index.ts';

const DEFAULT_TIMEOUT_MS = 5000;
const UNSAFE_CMD_CHARS = /[&|;<>^\r\n]/;

export class ProcessRunner implements IProcessRunner {
  run(request: ProcessRunRequest): Promise<ProcessRunResult> {
    const timeoutMs = request.timeoutMs ?? DEFAULT_TIMEOUT_MS;

    return new Promise<ProcessRunResult>((resolve) => {
      let stdout = '';
      let stderr = '';
      let settled = false;
      let timedOut = false;

      let command = request.executable;
      let spawnArgs = [...request.args];

      const isWinBatchCmd =
        process.platform === 'win32' &&
        (/\.(cmd|bat)$/i.test(request.executable) ||
          ['npm', 'pnpm', 'yarn'].includes(request.executable.toLowerCase()));

      if (isWinBatchCmd) {
        if (UNSAFE_CMD_CHARS.test(request.executable)) {
          resolve({
            exitCode: 1,
            stdout: '',
            stderr: 'Rejected unsafe .cmd/.bat executable path.',
            timedOut: false,
            errorMessage: 'Rejected unsafe .cmd/.bat executable path.',
          });
          return;
        }
        const batchTarget = /\.(cmd|bat)$/i.test(request.executable)
          ? request.executable
          : `${request.executable}.cmd`;
        command = process.env.ComSpec || 'cmd.exe';
        spawnArgs = ['/d', '/c', batchTarget, ...request.args];
      }

      const child = spawn(command, spawnArgs, {
        ...(request.cwd ? {cwd: request.cwd} : {}),
        shell: false,
        windowsHide: true,
        stdio: ['ignore', 'pipe', 'pipe'],
      });

      const timer = setTimeout(() => {
        if (settled) {
          return;
        }
        timedOut = true;
        child.kill('SIGKILL');
      }, timeoutMs);

      child.stdout?.setEncoding('utf8');
      child.stdout?.on('data', (chunk: string) => {
        stdout += chunk;
      });

      child.stderr?.setEncoding('utf8');
      child.stderr?.on('data', (chunk: string) => {
        stderr += chunk;
      });

      child.on('error', (error: Error) => {
        if (settled) {
          return;
        }
        settled = true;
        clearTimeout(timer);
        resolve({
          exitCode: null,
          stdout,
          stderr,
          timedOut,
          errorMessage: error.message,
        });
      });

      child.on('close', (code) => {
        if (settled) {
          return;
        }
        settled = true;
        clearTimeout(timer);
        resolve({
          exitCode: code,
          stdout,
          stderr,
          timedOut,
        });
      });
    });
  }
}
