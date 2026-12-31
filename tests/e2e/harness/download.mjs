// Fetches what the harness tests with and does not build itself.

import { execFile } from 'node:child_process';
import { createHash } from 'node:crypto';
import { mkdir, readFile, rename, rm } from 'node:fs/promises';
import { basename, join } from 'node:path';
import { promisify } from 'node:util';
import { HARNESS_ROOT } from './stack.mjs';

const exec = promisify(execFile);
const sha256Of = bytes => createHash('sha256').update(bytes).digest('hex');

// A released file, pinned by checksum so that a replaced download fails the run.
export async function download({ url, sha256 }) {
  const target = join(HARNESS_ROOT, '.cache', basename(new URL(url).pathname));
  const cached = await readFile(target).catch(() => null);
  if (cached && sha256Of(cached) === sha256) {
    return target;
  }

  await mkdir(join(HARNESS_ROOT, '.cache'), { recursive: true });
  const partial = `${target}.partial`;
  await exec('curl', ['--fail', '--silent', '--show-error', '--location', '--output', partial, url]);
  const actual = sha256Of(await readFile(partial));
  if (actual !== sha256) {
    await rm(partial, { force: true });
    throw new Error(`${url} has SHA-256 ${actual}, not the pinned ${sha256}.`);
  }

  await rename(partial, target);
  return target;
}
