# A tuner with one channel that never ends, run inside the Jellyfin container. Everyone who connects
# gets a stream of their own at once. ffmpeg could serve it by itself, but only to one viewer at a
# time, and Jellyfin finds no channel when it comes back too soon.

use strict;
use warnings;
use IO::Socket::INET;

my $server = IO::Socket::INET->new(LocalPort => 9000, Listen => 5, ReuseAddr => 1);
if (!$server) {
  # An earlier run left one up.
  exit 0 if $!{EADDRINUSE};
  die "The tuner cannot listen: $!";
}

# Whoever started this may go on: it is listening.
exit 0 if fork;
$SIG{CHLD} = 'IGNORE';
open STDIN, '<', '/dev/null';
open STDOUT, '>', '/dev/null';
open STDERR, '>', '/tmp/tv/log';

while (1) {
  my $viewer = $server->accept or next;
  next if fork;

  my $request = <$viewer> // '';
  while (my $header = <$viewer>) {
    last if $header =~ /^\r?\n$/;
  }

  $viewer->autoflush(1);
  print $viewer "HTTP/1.1 200 OK\r\nContent-Type: video/mp2t\r\nConnection: close\r\n\r\n";
  exit 0 if $request =~ /^HEAD /;
  open STDOUT, '>&', $viewer;
  exec qw(/usr/lib/jellyfin-ffmpeg/ffmpeg -loglevel error
    -re -f lavfi -i testsrc2=size=640x360:rate=25 -re -f lavfi -i sine=frequency=440:sample_rate=48000
    -c:v libx264 -preset ultrafast -profile:v baseline -pix_fmt yuv420p -g 25 -b:v 800k -c:a aac -ac 2
    -f mpegts pipe:1);
}
