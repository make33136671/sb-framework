#!/usr/bin/env perl
# 机械替换 Result.X(...) -> 新形态（docs/API_REDESIGN_PLAN.md §2）。
#   Result.Fail(msg)                -> throw ApiException.BusinessRule(msg)
#   Result.Success(x)               -> x
#   Result.Success(msg, x)          -> x        （msg 一律忽略，成功不再带文案）
#   Result.Success(msg)             -> Void      （成功无响应体）
#   Result.Page(items, total[, msg])-> PagedResult<object>.From(items, total)
#   Result.Invalid(msg[, ...])      -> throw ApiException.Unauthorized(msg)
# 只处理括号内不含嵌套括号的调用（先跑一遍扫出嵌套的，人工改）。
use strict;
use warnings;
use File::Find;
use File::Temp qw(tempfile);

my @files;
find(sub {
    return unless /\.cs$/;
    return if $File::Find::dir =~ m{/(obj|bin)/};
    push @files, $File::Find::name;
}, @ARGV);

sub split_args {
    my ($s) = @_;
    my @parts;
    my $depth = 0; my $cur = '';
    my @chars = split //, $s;
    for my $i (0 .. $#chars) {
        my $c = $chars[$i];
        if ($c eq '{' || $c eq '(' || $c eq '[') { $depth++; $cur .= $c; next; }
        if ($c eq '}' || $c eq ')' || $c eq ']') { $depth--; $cur .= $c; next; }
        if ($c eq ',' && $depth == 0) { push @parts, $cur; $cur = ''; next; }
        $cur .= $c;
    }
    push @parts, $cur if length $cur;
    return map { my $t = $_; $t =~ s/^\s+|\s+$//g; $t } @parts;
}

# 从 open_paren 位置向后找匹配的右括号
sub match_paren {
    my ($text, $start) = @_;
    my $depth = 0;
    for my $i ($start .. length($text) - 1) {
        my $c = substr($text, $i, 1);
        $depth++ if $c eq '(';
        if ($c eq ')') {
            $depth--;
            return $i if $depth == 0;
        }
    }
    return -1;
}

my $changed = 0;
for my $f (@files) {
    open(my $fh, '<:raw', $f) or next;
    local $/; my $t = <$fh>; close $fh;
    next unless $t =~ /Result\.(Success|Fail|Page|Invalid)\s*\(/;
    my $orig = $t;

    # 反复扫描，从后往前替换，避免偏移错乱
    my @sites;
    while ($t =~ /Result\.(Success|Fail|Page|Invalid)\s*\(/g) {
        push @sites, [$-[0], $1, $+[0] - 1];   # start, kind, paren index
    }
    for my $site (reverse @sites) {
        my ($start, $kind, $paren) = @$site;
        my $close = match_paren($t, $paren);
        next if $close < 0;
        my $inner = substr($t, $paren + 1, $close - $paren - 1);
        my @args = split_args($inner);

        my $repl;
        if ($kind eq 'Fail') {
            my $msg = $args[0] // '""';
            $repl = "throw ApiException.BusinessRule($msg)";
        } elsif ($kind eq 'Invalid') {
            my $msg = $args[0] // '""';
            $repl = "throw ApiException.Unauthorized($msg)";
        } elsif ($kind eq 'Page') {
            my $items = $args[0] // 'new List<object>()';
            my $total = $args[1] // '0';
            $repl = "PagedResult<object>.From($items, $total)";
        } else { # Success
            if (@args >= 2) { $repl = $args[1]; }
            elsif (@args == 1) { $repl = 'Void'; }
            else { $repl = 'Void'; }
        }
        substr($t, $start, $close - $start + 1) = $repl;
    }

    if ($t ne $orig) {
        open(my $out, '>:raw', $f) or die "write $f: $!";
        print $out $t; close $out;
        $changed++;
        print "patched $f\n";
    }
}
print "total files changed: $changed\n";
