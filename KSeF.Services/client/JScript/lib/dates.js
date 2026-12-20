// Operacje na datach

// Zwraca datę w formacie, którego wymaga KSeF (ISO 8601, czas UTC), np. "2026-12-20T13:45:00Z"
// Argumenty:
//	date:	obiekt Date
function toIsoDate(date) {
	return date.getUTCFullYear() + "-" + twoDigits(date.getUTCMonth() + 1) + "-" + twoDigits(date.getUTCDate())
		+ "T" + twoDigits(date.getUTCHours()) + ":" + twoDigits(date.getUTCMinutes()) + ":" + twoDigits(date.getUTCSeconds()) + "Z";
}

// Zwraca datę sprzed podanej liczby dni (obiekt Date)
function daysAgo(days) {
	return new Date(new Date().getTime() - days * 24 * 60 * 60 * 1000);
}

// Pomocnicza: dopełnia liczbę zerem do dwóch cyfr
function twoDigits(number) {
	return (number < 10 ? "0" : "") + number;
}

// Zwraca datę bez czasu (wg zegara komputera), np. "2026-12-20"
// Argumenty:
//	date:	obiekt Date
function toLocalDate(date) {
	return date.getFullYear() + "-" + twoDigits(date.getMonth() + 1) + "-" + twoDigits(date.getDate());
}

// Zwraca czas (wg zegara komputera) bez separatorów, np. "134500"
// Argumenty:
//	date:	obiekt Date
function toTimeDigits(date) {
	return twoDigits(date.getHours()) + twoDigits(date.getMinutes()) + twoDigits(date.getSeconds());
}
