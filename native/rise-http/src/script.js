// What proxy scripts may call. lookUp and myIpAddress are given by the player.
var alert = function () {};

function isPlainHostName(host) {
  return host.indexOf(".") < 0 && host.indexOf(":") < 0;
}

function dnsDomainIs(host, domain) {
  return host.length >= domain.length && host.slice(host.length - domain.length) === domain;
}

function localHostOrDomainIs(host, full) {
  return host === full || full.indexOf(host + ".") === 0;
}

function isResolvable(host) {
  return dnsResolve(host) !== null;
}

function dnsResolve(host) {
  var address = lookUp(host);
  return address === undefined ? null : address;
}

function dnsDomainLevels(host) {
  return host.split(".").length - 1;
}

function convert_addr(address) {
  var parts = /^(\d{1,3})\.(\d{1,3})\.(\d{1,3})\.(\d{1,3})$/.exec(address);
  if (!parts || parts.slice(1).some(function (part) { return part > 255; })) return null;
  return ((parts[1] << 24) | (parts[2] << 16) | (parts[3] << 8) | parts[4]) >>> 0;
}

function isInNet(host, net, mask) {
  var address = convert_addr(host);
  if (address === null) address = convert_addr(dnsResolve(host) || "");
  var wanted = convert_addr(net), bits = convert_addr(mask);
  if (address === null || wanted === null || bits === null) return false;
  return (address & bits) === (wanted & bits);
}

function shExpMatch(text, pattern) {
  var escaped = pattern.replace(/[.+^${}()|[\]\\]/g, "\\$&");
  return new RegExp("^" + escaped.replace(/\*/g, ".*").replace(/\?/g, ".") + "$").test(text);
}

// Now, as the parts a range is compared with, and the range without its "GMT".
function rangeOf(given) {
  var range = Array.prototype.slice.call(given), now = new Date();
  var isGmt = range[range.length - 1] === "GMT";
  if (isGmt) {
    range.pop();
    now = new Date(now.getTime() + now.getTimezoneOffset() * 60000);
  }
  return { range: range, now: now };
}

// A range that ends before it starts goes over the end of the week, day or year.
function isWithin(value, from, to) {
  return from <= to ? from <= value && value <= to : from <= value || value <= to;
}

function weekdayRange() {
  var given = rangeOf(arguments), days = ["SUN", "MON", "TUE", "WED", "THU", "FRI", "SAT"];
  var from = days.indexOf(given.range[0]);
  var to = given.range.length > 1 ? days.indexOf(given.range[1]) : from;
  return from >= 0 && to >= 0 && isWithin(given.now.getDay(), from, to);
}

function timeRange() {
  var given = rangeOf(arguments), range = given.range, now = given.now;
  if (range.length === 1) return now.getHours() === range[0];
  var half = range.length / 2;
  if (half !== 1 && half !== 2 && half !== 3) return false;
  // What is left out of the end is its last minute or second.
  var seconds = function (parts, rest) {
    return parts[0] * 3600 + (half > 1 ? parts[1] : rest) * 60 + (half > 2 ? parts[2] : rest);
  };
  var value = now.getHours() * 3600 + now.getMinutes() * 60 + now.getSeconds();
  return isWithin(value, seconds(range.slice(0, half), 0), seconds(range.slice(half), 59));
}

function dateRange() {
  var given = rangeOf(arguments), range = given.range, now = given.now;
  var months = ["JAN", "FEB", "MAR", "APR", "MAY", "JUN", "JUL", "AUG", "SEP", "OCT", "NOV", "DEC"];
  if (range.length === 0 || (range.length > 1 && range.length % 2 !== 0)) return false;
  var half = range.length === 1 ? 1 : range.length / 2;
  var from = range.slice(0, half), to = range.length === 1 ? from : range.slice(half);
  // Only what the range names is compared: a day, a month, a year or several of them.
  var number = function (parts, today) {
    return parts.reduce(function (sum, part, place) {
      if (typeof from[place] === "string") return sum + (today ? now.getMonth() : months.indexOf(part)) * 100;
      if (from[place] > 31) return sum + (today ? now.getFullYear() : part) * 10000;
      return sum + (today ? now.getDate() : part);
    }, 0);
  };
  return isWithin(number(from, true), number(from, false), number(to, false));
}
