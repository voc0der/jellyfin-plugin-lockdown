// "Images and users" in section 10 of HANDOFF.md, asked of the server directly. users.spec.mjs has
// the other half.

import { expect, test } from '@playwright/test';
import { answer } from './harness/probes.mjs';
import { NAMES, configure, jellyfin, newUser, removeUser, signIn, strangerGets, upload } from './harness/stack.mjs';

const stack = JSON.parse(process.env.LOCKDOWN_E2E);
const { base, items, adminId, adminToken } = stack;
const every = mode => ({ ItemImages: mode, NamedImages: mode, UserImages: mode });
const get = path => jellyfin(base, 'GET', path, { token: adminToken });
const with_ = (path, query) => query ? `${path}${path.includes('?') ? '&' : '?'}${query}` : path;

// Every address Jellyfin serves a picture at, with the tag Jellyfin gives out for it.
let pictures;

test.beforeAll(async () => {
  const film = await get(`/Items/${items.h264}`);
  const { Chapters } = await get(`/Items/${items.chapters}`);
  const named = async (kind, name) => {
    const { ImageTags } = await get(`/${kind}/${encodeURIComponent(name)}`);
    return { path: `/${kind}/${encodeURIComponent(name)}/Images/Primary`, tag: ImageTags.Primary };
  };
  const indexed = ({ path, tag }) => ({ path: `${path}/0`, tag });

  const item = `/Items/${items.h264}/Images`;
  const [artist, genre, musicGenre, person, studio] = await Promise.all([
    named('Artists', NAMES.artist), named('Genres', NAMES.genre), named('MusicGenres', NAMES.musicGenre), named('Persons', NAMES.person), named('Studios', NAMES.studio)
  ]);
  const user = (await get(`/Users/${adminId}`)).PrimaryImageTag;
  pictures = [
    { path: `${item}/Primary`, tag: film.ImageTags.Primary },
    { path: `${item}/Backdrop`, tag: film.BackdropImageTags[0] },
    { path: `${item}/Backdrop?imageIndex=1`, tag: film.BackdropImageTags[1] },
    { path: `${item}/Backdrop/1`, tag: film.BackdropImageTags[1] },
    { path: `/Items/${items.chapters}/Images/Chapter`, tag: Chapters[0].ImageTag },
    { path: `/Items/${items.chapters}/Images/Chapter/1`, tag: Chapters[1].ImageTag },
    indexed(artist),
    genre, indexed(genre),
    musicGenre, indexed(musicGenre),
    person, indexed(person),
    studio, indexed(studio),
    { path: `/UserImage?userId=${adminId}`, tag: user },
    { path: `/Users/${adminId}/Images/Primary`, tag: user },
    { path: `/Users/${adminId}/Images/Primary/0`, tag: user }
  ];
  // A tag that is missing would make "allows the right tag" the same test as "refuses none".
  expect(pictures.filter(({ tag }) => !/^[0-9a-f]{32}$/.test(tag))).toEqual([]);
});

test('RequireTag serves a picture to whoever has its tag, exactly as Jellyfin would, and to nobody else', async () => {
  test.setTimeout(60_000);
  const right = ({ path, tag }) => with_(path, `tag=${tag}`);
  await configure(stack, {});
  const stock = await Promise.all(pictures.map(picture => answer(base, right(picture))));
  expect(stock.map(({ status }) => status)).toEqual(pictures.map(() => 200));

  await configure(stack, every('RequireTag'));
  expect(await Promise.all(pictures.map(picture => answer(base, right(picture))))).toEqual(stock);

  for (const picture of pictures) {
    const { path, tag } = picture;
    // Another picture's tag, a changed one, and Jellyfin's tag for something that is not a picture.
    const others = [pictures.find(other => other.tag !== tag).tag, tag.replace(/^./, first => first === '0' ? '1' : '0'), stack.before.source.h264.ETag];
    for (const query of ['', 'tag=', ...others.map(other => `tag=${other}`)]) {
      expect(await strangerGets(base + with_(path, query)), with_(path, query)).toBe(401);
    }

    expect(await strangerGets(base + right(picture), 'HEAD'), path).toBe(200);
    expect(await strangerGets(base + path, 'HEAD'), path).toBe(401);
  }
});

test('the address with everything in its path takes the tag from there', async () => {
  const [{ tag }] = pictures;
  const old = value => `${base}/Items/${items.h264}/Images/Primary/0/${value}/Jpg/100/100/0/0`;
  await configure(stack, every('RequireTag'));

  expect(await strangerGets(old(tag))).toBe(200);
  expect(await strangerGets(old('0'.repeat(32)))).toBe(401);
  expect(await strangerGets(`${old('0'.repeat(32))}?tag=${tag}`)).toBe(401);
});

test('a missing picture is still 404', async () => {
  const plain = await newUser(stack, 'no-picture');
  const missing = [
    `/Items/${items.h264}/Images/Logo`,
    `/Items/${items.h264}/Images/Backdrop/7`,
    `/Items/${items.h264}/Images/Chapter`,
    `/Items/${items.chapters}/Images/Chapter/9`,
    `/Items/${'1'.repeat(32)}/Images/Primary`,
    `/Persons/Nobody/Images/Primary`,
    `/Studios/Nobody/Images/Primary/0`,
    `/UserImage?userId=${plain.id}`,
    `/UserImage?userId=${'1'.repeat(32)}`
  ];
  await configure(stack, {});
  const stock = await Promise.all(missing.map(path => answer(base, path)));
  expect(stock.map(({ status }) => status)).toEqual(missing.map(() => 404));

  await configure(stack, every('RequireTag'));
  expect(await Promise.all(missing.map(path => answer(base, path)))).toEqual(stock);
});

test('no way of writing an address gets around the tag', async () => {
  const film = `/Items/${items.h264}/Images`;
  const chapter = `/Items/${items.chapters}/Images/Chapter`;
  const [{ tag }] = pictures;
  const wrong = '0'.repeat(32);
  const tricks = [
    ...['0x1', '%231', '%2B1', '%201', '1%20', '01', '1.0', '1e0'].flatMap(index => [`${film}/Backdrop?imageIndex=${index}`, `${chapter}?imageIndex=${index}`, `${film}/Backdrop/${index}`]),
    `${film}/Backdrop?imageIndex=1&imageIndex=9`, `${film}/Backdrop?imageIndex=&imageIndex=9`, `${film}/Backdrop?IMAGEINDEX=1`, `${film}/Backdrop/1?imageIndex=9`,
    `${film}/0`, `${film}/primary`, `${film}/PRIMARY`, `${film}/%50rimary`, `${film}/%20Primary`, `${film}/Primary,Primary`, `${film}/Primary,Art`,
    `${film}/Primary?tag=${wrong}&tag=${tag}`, `${film}/Primary?tag=${tag.toUpperCase()}`, `${film}/Primary/?imageIndex=9`,
    `/items/${items.h264}/images/primary`, `/Items/%7B${stack.items.h264.replace(/(.{8})(.{4})(.{4})(.{4})(.{12})/, '$1-$2-$3-$4-$5')}%7D/Images/Primary`,
    `/Persons/${NAMES.person.toLowerCase()}/Images/Primary`, `/Persons/${encodeURIComponent(NAMES.person)}/Images/0`, `/persons/%48arness%20Person/images/primary`,
    `/UserImage?USERID=${adminId}`, `/UserImage?userId=${adminId}&userId=${'1'.repeat(32)}`, `/Users/${adminId}/Images/Logo/9`, `/userimage?userId=%7B${adminId}%7D`
  ];
  await configure(stack, {});
  const open = await Promise.all(tricks.map(path => strangerGets(base + path)));
  // Otherwise this shows nothing.
  expect(open.filter(status => status === 200).length).toBeGreaterThan(20);

  for (const mode of ['RequireTag', 'RequireLogin']) {
    await configure(stack, every(mode));
    const now = await Promise.all(tricks.map(path => strangerGets(base + path)));
    expect(tricks.filter((_, i) => ![400, 401, 404].includes(now[i])), mode).toEqual([]);
    // Nor is one that exists reported as missing, which would mean that Lockdown let it through.
    expect(tricks.filter((_, i) => open[i] === 200 && now[i] !== 401), mode).toEqual([]);
  }
});

test('RequireLogin takes a login, however it is sent, and no tag', async () => {
  const user = await newUser(stack, 'looker');
  const { token } = await signIn(base, user, { device: 'looker' });
  await configure(stack, every('RequireLogin'));

  for (const { path, tag } of pictures) {
    expect(await strangerGets(base + with_(path, `tag=${tag}`)), path).toBe(401);
    // The chapters are in the library this user does not see.
    const expected = path.includes(items.chapters) ? 404 : 200;
    expect(await strangerGets(base + with_(path, `api_key=${token}`)), path).toBe(expected);
    expect(await strangerGets(base + with_(path, `ApiKey=${token}`)), path).toBe(expected);
    expect(await strangerGets(base + path, 'GET', { Authorization: `MediaBrowser Token="${token}"` }), path).toBe(expected);
  }

  expect(await strangerGets(`${base}/Items/${items.h264}/Images/Logo`)).toBe(401);
  expect(await strangerGets(`${base}/Items/${items.h264}/Images/Logo?api_key=${token}`)).toBe(404);
});

test('a login is held to what its user may see, tag or no tag', async () => {
  const user = await newUser(stack, 'peeker');
  const { token } = await signIn(base, user, { device: 'peeker' });
  const { ImageTags } = await get(`/Items/${items.secret}`);
  await configure(stack, every('RequireTag'));

  const poster = `${base}/Items/${items.secret}/Images/Primary`;
  expect(await strangerGets(`${poster}?api_key=${token}&tag=${ImageTags.Primary}`)).toBe(404);
  expect(await strangerGets(`${poster}?api_key=${adminToken}`)).toBe(200);
});

test('a new picture ends the old tag', async () => {
  const user = await newUser(stack, 'changer', { listed: true });
  const tagNow = async () => (await get(`/Users/${user.id}`)).PrimaryImageTag;
  const picture = tag => strangerGets(`${base}/UserImage?userId=${user.id}&tag=${tag}`);
  await configure(stack, every('RequireTag'));

  try {
    const old = await tagNow();
    expect(await picture(old)).toBe(200);
    await upload(base, adminToken, `/UserImage?userId=${user.id}`);
    expect(await tagNow()).not.toBe(old);
    expect(await picture(old)).toBe(401);
    expect(await picture(await tagNow())).toBe(200);
  } finally {
    await removeUser(stack, user);
  }
});
