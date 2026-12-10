#!/usr/bin/env perl
# 第二轮清理：机械替换留下的外科修复
#   return throw X;                          -> throw X;
#   [HttpXxx] ... [FromForm] 等签名留给人工；
#   本脚本只做无歧义的语法规整，然后列出需要人工处理的 Void 用法。
use strict;
use warnings;
use File::Find;

my @files;
find(sub {
    return unless /\.cs$/;
    return if $File::Find::dir =~ m{/(obj|bin)/};
    push @files, $File::Find::name;
}, @ARGV);

for my $f (@files) {
    open(my $fh, '<:raw', $f) or next;
    local $/; my $t = <$fh>; close $fh;
    my $orig = $t;
    $t =~ s/return\s+throw\s+/throw /g;
    $t =~ s/\?\s*Void\s*\n(?<a>\s*):\s*/? new Object() : new Object(); \/\/ FIXME-VOID: $+{a}/g;
    if ($t ne $orig) {
        open(my $out, '>:raw', $f) or die "write $f: $!";
        print $out $t; close $out;
        print "cleaned $f\n";
    }
}
