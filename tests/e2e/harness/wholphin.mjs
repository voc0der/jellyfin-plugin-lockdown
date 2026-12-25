// Wholphin, a third-party Android TV client. Its video requests carry no login either, but name
// the playback session as well as the tag.

import { TV, above, beside, under } from './device.mjs';
import { FILE_REFUSED, assertPictures, assertPlays, assertWatches } from './playback.mjs';
import { CHANNELS, FILMS } from './stack.mjs';

const APP = 'com.github.damontecres.wholphin';

export const wholphin = {
  name: 'wholphin',
  title: 'Wholphin 1.1.2',
  device: TV,
  app: APP,
  apk: {
    url: 'https://github.com/damontecres/Wholphin/releases/download/v1.1.2/Wholphin-default-release-1.1.2-0-gc530f5c5-63-x86_64.apk',
    sha256: '60305215500d033ffd55333adc0066a8ab15dc146f2262735cbb6e7e60ce692d'
  },

  async run({ device, stack, recorder, user }) {
    const film = 'vp9';

    await device.launch(APP);
    await device.see('Add Server');
    await device.moveTo('Add Server', 'DPAD_DOWN');
    await device.press('DPAD_CENTER');
    await device.see('Enter server address');
    await device.moveTo('Enter server address', 'DPAD_DOWN');
    await device.press('DPAD_CENTER');
    await device.fill('http://127.0.0.1:8096');
    await device.press('ENTER');

    await device.see('Select User');
    await device.moveTo(user.name, 'DPAD_RIGHT', 20, under);
    await device.press('DPAD_CENTER');
    await device.see('Use username/password');
    await device.moveTo('Use username/password', 'DPAD_DOWN');
    await device.press('DPAD_CENTER');
    // The keyboard is already open here: the select key would type its first letter.
    await device.fill(user.password);
    await device.press('ENTER');

    await device.see('Recently added in Films');
    // A film with a poster has its title at the top of the screen while it has the focus.
    await device.moveTo(FILMS[film].title, 'DPAD_DOWN', 10, above);
    await device.press('DPAD_CENTER');
    await device.see('Play');
    await device.moveTo('Play', 'DPAD_DOWN');
    await device.press('DPAD_CENTER');

    // It asks for profile pictures by user alone. They stay blank.
    const loses = [/\/UserImage$/i];
    const client = 'Wholphin';
    const plays = await assertPlays({ name: 'wholphin', stack, recorder, client, user, film, carries: ['playSessionId', 'tag'], loses });
    const pictures = await assertPictures({ name: 'wholphin', recorder, client, loses });

    const watch = async (tuner, expected) => {
      await device.launch(APP);
      await device.see('Recently added in Films');
      recorder.requests.length = 0;
      await device.press('DPAD_LEFT');
      await device.moveTo('Live TV', 'DPAD_DOWN');
      await device.press('DPAD_CENTER');
      await device.see(CHANNELS[tuner]);
      await device.moveTo(CHANNELS[tuner], 'DPAD_DOWN', 4, beside);
      await device.press('DPAD_CENTER');
      return assertWatches({ name: `wholphin-${tuner}-channel`, stack, recorder, client, user, channel: stack.channels[tuner], ...expected });
    };
    return [
      plays, pictures,
      `channel: ${await watch('local', { method: 'DirectPlay', carries: ['playSessionId'] })}`,
      `internet channel: ${await watch('internet', { method: 'Transcode', carries: [], loses: FILE_REFUSED })}`
    ];
  }
};
