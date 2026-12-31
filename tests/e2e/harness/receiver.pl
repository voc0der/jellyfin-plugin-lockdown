# Keeps what is posted to it, one body to a line of /tmp/received. Run inside the Jellyfin container, because
# there Jellyfin can reach it wherever the harness itself is running.

use strict;
use warnings;
use IO::Socket::INET;

my $server = IO::Socket::INET->new(LocalAddr => '127.0.0.1', LocalPort => 9100, Listen => 5, ReuseAddr => 1)
  or die "The receiver cannot listen: $!";
open my $received, '>>', '/tmp/received' or die "The receiver cannot write: $!";
$received->autoflush(1);

# Whoever started this may go on: it is listening.
exit 0 if fork;
open STDIN, '<', '/dev/null';
open STDOUT, '>', '/dev/null';
open STDERR, '>', '/dev/null';

while (1) {
  my $sender = $server->accept or next;
  my $length = 0;
  while (my $header = <$sender>) {
    last if $header =~ /^\r?\n$/;
    $length = $1 if $header =~ /^content-length:\s*(\d+)/i;
  }

  read $sender, my $body, $length;
  $body =~ s/\r?\n/ /g;
  print $received "$body\n";
  print $sender "HTTP/1.1 204 No Content\r\nConnection: close\r\n\r\n";
  close $sender;
}
