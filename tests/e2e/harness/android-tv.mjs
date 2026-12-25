// Jellyfin for Android TV, the client this whole design turns on: its video requests carry no
// login, only the ETag it was given, as `tag`.

import { TV, above } from './device.mjs';
import { FILE_REFUSED, assertPictures, assertPlays, assertWatches } from './playback.mjs';
import { CHANNELS, FILMS } from './stack.mjs';

const APP = 'org.jellyfin.androidtv';

export const androidTv = {
  name: 'android-tv',
  title: 'Jellyfin for Android TV 0.20.3',
  device: TV,
  app: APP,
  apk: {
    url: 'https://github.com/jellyfin/jellyfin-androidtv/releases/download/v0.20.3/jellyfin-androidtv-v0.20.3-release.apk',
    sha256: 'db5c41231de546b9444c2a24d4c6b754f8479ce40bdfce1928ee3261fa00914a'
  },

  async run({ device, stack, recorder, user }) {
    const film = 'vp9';

    await device.launch(APP);
    await device.see('Enter server address');
    await device.press('DPAD_CENTER');
    await device.fill('http://127.0.0.1:8096');
    await device.press('ENTER');

    // Everyone on the list has a card. The name is filled in for whoever is picked.
    await device.see('Add account');
    await device.moveTo(user.name, 'DPAD_RIGHT', 20);
    await device.press('DPAD_CENTER');
    await device.see('Use a password');
    await device.moveTo('Use a password', 'DPAD_DOWN');
    await device.press('DPAD_CENTER');
    await device.fill(user.password);
    await device.press('ENTER');

    await device.see('Recently added in Films');
    await device.moveTo(FILMS[film].title, 'DPAD_DOWN', 4);
    await device.press('DPAD_CENTER');
    await device.see('Play');
    await device.press('DPAD_CENTER');

    const client = 'Jellyfin for Android TV';
    const plays = await assertPlays({ name: 'android-tv', stack, recorder, client, user, film, carries: ['tag'], signedTag: true });
    const pictures = await assertPictures({ name: 'android-tv', recorder, client });

    const watch = async (tuner, expected) => {
      recorder.requests.length = 0;
      await device.launch(APP);
      await device.see('Live TV');
      await device.moveTo('Live TV', 'DPAD_RIGHT', 4);
      await device.press('DPAD_CENTER');
      await device.see('Other channels');
      // The name of the channel that has the focus is at the top of the screen.
      await device.moveTo(CHANNELS[tuner], 'DPAD_RIGHT', 4, above);
      await device.press('DPAD_CENTER');
      return assertWatches({ name: `android-tv-${tuner}-channel`, stack, recorder, client, user, channel: stack.channels[tuner], ...expected });
    };
    return [
      plays, pictures,
      `channel: ${await watch('local', { method: 'DirectPlay', carries: ['tag'] })}`,
      `internet channel: ${await watch('internet', { method: 'Transcode', carries: [], loses: FILE_REFUSED })}`
    ];
  }
};
