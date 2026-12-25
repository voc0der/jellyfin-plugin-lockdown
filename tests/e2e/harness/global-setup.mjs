import { join } from 'node:path';
import { HARNESS_ROOT, JELLYFIN_IMAGE, KEEP_HINT, startStack, stopStack } from './stack.mjs';

// Builds the plugin, boots Jellyfin with it, and hands the stack to the tests through the
// environment.
export default async function globalSetup() {
  const started = Date.now();
  const reused = !!process.env.LOCKDOWN_E2E;
  const stack = await startStack();
  process.env.LOCKDOWN_E2E = JSON.stringify(stack);
  console.log(`Jellyfin ${stack.jellyfinVersion} (${JELLYFIN_IMAGE}) at ${stack.base}, ready in ${((Date.now() - started) / 1000).toFixed(1)}s`);

  return async () => {
    if (reused || process.env.HARNESS_KEEP) {
      console.log(KEEP_HINT);
      return;
    }

    await stopStack({ logDir: join(HARNESS_ROOT, 'test-results') });
  };
}
