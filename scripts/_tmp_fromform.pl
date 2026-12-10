#!/usr/bin/env perl
# [FromForm] 参数 → 单一 [FromBody] 类型化 DTO（docs/API_REDESIGN_PLAN.md §1.3）
#
# 规则：
#   - 含 IFormFile / IFormFileCollection / IFormCollection 的 action：保留 [FromForm]，加 [AllowMultipart]（人工确认）
#   - 其余 action：把 N 个 [FromForm] 参数折叠成一个 DTO 参数
#       * N == 1 且参数是复杂类型（首个字母大写、非 string/int/bool/decimal/double/DateTime/Guid 等）
#         → 直接用该类型（如 [FromForm] Admin admin → [FromBody] Admin admin）
#       * N == 1 且是简单类型 X name → 生成 Record Dto(string name)，参数改为 [FromBody] XxxRequest request
#       * N > 1 → 生成 Record Dto(全部字段)，参数改为 [FromBody] XxxRequest request
#     并把方法体里对这些参数的引用改成 request.<Name>
#
# 用法：perl fromform_to_body.pl <file.cs> [--dry]
use strict;
use warnings;

my $file = shift or die "usage: $0 <file.cs>\n";
my $dry = grep { $_ eq '--dry' } @ARGV;

open(my $fh, '<:raw', $file) or die "$file: $!";
local $/;
my $src = <$fh>;
close $fh;

my $class = $src;
$class =~ /class\s+(\w+)/ or die "no class in $file";
my $className = $1;

# 预先插入 Using（System.ComponentModel.DataAnnotations 用于 MaxLength）
unless ($src =~ /using System\.ComponentModel\.DataAnnotations;/) {
    if ($src =~ /using System\.Text\.Json;/ ) {
        $src =~ s/(using System\.Text\.Json;)/using System.ComponentModel.DataAnnotations;\n$1/;
    }
}

my @dtos;
my $changed = 0;

# 匹配方法签名（含多行）
while ($src =~ /(?<attrs>(?:[ \t]*\[[^\]\n]*\][ \t]*\n)*)[ \t]*(?<mods>public|private|protected|internal)[ \t]+(?:async[ \t]+)?(?<ret>[^\s(]+)[ \t]+(?<name>\w+)[ \t]*\((?<params>[^)]*)\)/g) {
    my ($mstart, $mend) = ($-[0], $+[0]);
    my $params = $+{params};
    my $mName = $+{name};
    next unless $params =~ /\[FromForm\]/;
    next if $params =~ /IFormFile|IFormFileCollection|IFormCollection/;

    my @raw = split /,(?![^(]*\))/, $params;
    my @fields;      # { attr_usings, type, name, default }
    my @renames;     # [oldName, needsRename]
    my $nonFormCount = 0;
    for my $p (@raw) {
        $p =~ s/^\s+|\s+$//g;
        next if $p eq '';
        my $isForm = $p =~ s/\[FromForm(?:\([^)]*\))?\]\s*//;
        $p =~ s/^\s+//;
        if (!$isForm) { $nonFormCount++; next; }
        # type name [= default]
        my ($type, $nameAndRest) = $p =~ /^(\S.*?)\s+(\w+.*)$/;
        next unless defined $type;
        my ($name, $default) = $nameAndRest =~ /^(\w+)\s*(?:=\s*(.*))?$/;
        push @fields, { type => $type, name => $name, default => $default };
        push @renames, $name;
    }
    next if @fields == 0;

    my @names = map { $_->{name} } @fields;
    my $simpleTypes = qr/^(?:string|string\?|int|int\?|long|long\?|bool|bool\?|decimal|decimal\?|double|double\?|float|float\?|DateTime|DateTime\?|Guid|Guid\?)$/;

    my ($dtoName, $paramName, $dtoDecl, $newParam);
    if (@fields == 1 && $nonFormCount == 0 && $fields[0]{type} !~ $simpleTypes) {
        # 单个复杂对象：直接 [FromBody]
        my $f = $fields[0];
        $newParam = "[FromBody] $f->{type} $f->{name}";
        $dtoName = undef;
        $paramName = $f->{name};
    } else {
        # 折叠成 DTO
        $dtoName = $className . '_' . $mName . '_Request';
        $dtoName =~ s/_[a-z]/\U$&/g;
        $dtoName =~ s/_//g;
        my @decls;
        for my $f (@fields) {
            # 未设置默认值时给字符串/可空类型一个安全默认，避免 JSON 缺字段报 400
            my $default = defined $f->{default} ? $f->{default} : ($f->{type} =~ /\?$/ ? 'null' : ($f->{type} eq 'string' ? '""' : undef));
            my $suffix = defined $default ? " = $default" : '';
            push @decls, "        $f->{type} $f->{name} { get; set; }$suffix";
        }
        $dtoDecl = "    /// <summary>$mName 的 JSON 请求体（由 [FromForm] 参数折叠而来）</summary>\n"
                 . "    public sealed record $dtoName\n    {\n" . join("\n", @decls) . "\n    }\n";
        $newParam = "[FromBody] $dtoName request";
        $paramName = 'request';
    }

    # 剩余（非 FromForm）参数保留
    my @keep;
    for my $p (@raw) {
        my $q = $p;
        $q =~ s/^\s+|\s+$//g;
        next if $q eq '';
        if ($q =~ /^\[FromForm/) { next; }
        push @keep, $q;
    }
    my $newParams = join(', ', ($paramName ? ($newParam) : ()), @keep);

    # 替换签名参数
    my $newSig = substr($src, $mstart, $mend - $mstart);
    $newSig =~ s/\([^)]*\)$/($newParams)/;
    substr($src, $mstart, $mend - $mstart) = $newSig;

    push @dtos, $dtoDecl if $dtoDecl;

    # 方法体里把裸参数引用替换为 request.Xxx
    if ($dtoName) {
        my $after = substr($src, $mend);
        if ($after =~ /(\{[^{}]*(?:\{[^{}]*\}[^{}]*)*\})/s) {
            my $body = $1;
            my $newBody = $body;
            for my $n (@names) {
                $newBody =~ s/(?<![\w."'_])$n(?![\w"'])/$paramName.$n/g;
            }
            # 修正 $paramName.$n 的拼接写法
            $newBody =~ s/$paramName\.(\w+)/$paramName.$1/g;
            my $start = $mend + index($after, $body);
            substr($src, $start, length($body)) = $newBody;
            # 修正：C# 里应为 request.Name
            my $seg = substr($src, $start, length($newBody));
            $seg =~ s/$paramName\./$paramName./g;
        }
    }
    $changed++;
}

# 修正方法体替换里可能的 "request.name" 小写开头（保持原参数名大小写即可，无需改）

if (@dtos) {
    # DTO 插到类的最后一个右花括号之前
    my $insert = "\n" . join("\n", @dtos) . "\n";
    my $idx = rindex($src, "}");
    # 去掉最后一个 namespace 的右括号，插在其前
    my $last = rindex(substr($src, 0, $idx), "}");
    substr($src, $last, 0) = $insert;
}

if ($changed) {
    if ($dry) {
        print "$file: would change $changed action(s), " . scalar(@dtos) . " DTO(s)\n";
    } else {
        open(my $out, '>:raw', $file) or die $!;
        print $out $src;
        close $out;
        print "$file: changed $changed action(s), " . scalar(@dtos) . " DTO(s)\n";
    }
}
