import {runCli} from './cliRunner.ts';

runCli(process.argv)
  .then((code) => {
    process.exitCode = code;
  })
  .catch((error: unknown) => {
    const message = error instanceof Error ? error.message : String(error);
    process.stderr.write(`Dev Doctor error: ${message}\n`);
    process.exitCode = 1;
  });
