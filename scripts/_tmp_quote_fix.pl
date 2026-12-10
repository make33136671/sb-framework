#!/usr/bin/env perl
# 修复第一轮机械替换的引号问题：Result.Fail("... , xxx") 这类调用里，
# split_args 把逗号当分隔符后，第一参数 "..." 缺少右引号 → 变成 "msg, xxx)
# 特征：throw ApiException.BusinessRule("... 整行没有第二个引号结尾，或 new X("a, b) 形式。
# 这里只处理确定性形态：行内出现 "..." 后紧跟 `, <其他 token>)` 且引号数量不配对 → 补引号。
use strict;
use warnings;
use File::Find;

my @files;
find(sub {
    return unless /\.cs$/;
    return if $File::Find::dir =~ m{/(obj|bin)/};
    push @files, $File::Find::name;
}, @ARGV);

my $total = 0;
for my $f (@files) {
    open(my $fh, '<:raw', $f) or next;
    local $/; my $t = <$fh>; close $fh;
    my @lines = split /\n/, $t, -1;
    my $changed = 0;
    for my $i (0 .. $#lines) {
        my $ln = $lines[$i];
        next unless $ln =~ /ApiException\.(BusinessRule|Unauthorized|Validation|BadRequest|Conflict|BusinessRule)\(/ || $ln =~ /throw ApiException/;
        # 统计未转义引号数量；奇数 → 少一个闭合引号
        my $q = () = $ln =~ /(?<!\\)"/g;
        next if $q % 2 == 0;
        # 在 " , <token> ) 结构处补引号：找到第一个 `, ` 之后、`)` 之前的位置
        if ($ln =~ /^(.*?")((?:[^"\n]*?))\)(;?)\s*$/) {
            # 已是 "…") 形态则补在引号内
        }
        # 形态 A: "xxx, yyy)   —— 字符串未闭合，尾部 ) 前缺 "
        if ($ln =~ /^(.*?)\((.*?)\.\.\.$/s) { }
        if ($ln =~ /(throw ApiException\.\w+\()"(.*)$/) {
            my ($head, $rest) = ($1, $2);
            # rest 形如: 消息, 变量) ;  或  消息);
            if ($rest =~ /^(.*?)(\)\s*;?\s*)$/s) {
                my $body = $1;
                my $tail = $2;
                # body 中最后一个引号没有闭合 → 直接补
                $lines[$i] = $head . '"' . $body . '")' . substr($tail, 1);
                $changed++;
                next;
            }
        }
        # 形态 B: 普通调用 X("aaa, bbb);  →  X("aaa", bbb);
        if ($ln =~ /(\(\s*)"(.*)$/) {
            my ($head, $rest) = ($1, $2);
            next unless $rest =~ /, /;
            $lines[$i] = $head . '"' . $rest;
            # 把第一个 ", " 改成 '", '
            $lines[$i] =~ s/^(\s*\()"()([^"]*?)(, )/$1"$3", /;
            $changed++;
        }
    }
    if ($changed) {
        open(my $out, '>:raw', $f) or die "write $f: $!";
        print $out join("\n", @lines);
        close $out;
        print "fixed $changed line(s) in $f\n";
        $total += $changed;
    }
}
print "total lines fixed: $total\n";
