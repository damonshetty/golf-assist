<?php
/**
 * Golf Assist course exporter (read-only).
 *
 * Run inside the Golf Directory WordPress install with WP-CLI:
 *   wp eval-file tools/exporter/export-courses.php <out-dir>
 *
 * Writes:
 *   <out-dir>/courses.json                 all published courses (git-ignored; regenerate any time)
 *   <out-dir>/sample/courses.sample.json   a fixed ~50-course fixture used by tests, eval and CI
 *   <out-dir>/geo/postcode-centroids.json  GB postcode district/sector centres (OGL v3.0)
 *
 * It only SELECTs. It never writes to the database, options or files outside <out-dir>.
 * It exports facts checked on each club's own website only. It never exports phone numbers, email
 * addresses, owner names, research notes, IP addresses or full postcodes.
 *
 * Fee rule (accuracy first): a fee is "hand re-checked" only when a person re-checked it on the club's own
 * site and the re-check is recorded with a date:
 *   - headline fee: the post is in the dirs_fee_recheck_log option and prices_checked is a YYYY-MM-DD date;
 *   - current-season fee: _dirs_cur_fee with _dirs_cur_src = "recheck YYYY-MM-DD";
 *   - 9-hole fee: the theme's own dirs_nine_fee() (dated re-check on the club's own domain, season not over).
 * A fee whose season has ended, a listing flagged unclear by an admin, and a temporarily closed listing never
 * get is_hand_rechecked = true. Everything else is exported with is_hand_rechecked = false ("fee unknown"
 * for filtering and ranking).
 */
defined( 'ABSPATH' ) || exit( 1 );
$out = rtrim( (string) ( $args[0] ?? '' ), '/' );
if ( '' === $out || ! is_dir( $out ) ) {
	WP_CLI::error( 'Usage: wp eval-file export-courses.php <existing-out-dir>' );
}
global $wpdb;
$t = $wpdb->prefix . 'geodir_gd_place_detail';

$log = array();
foreach ( (array) get_option( 'dirs_fee_recheck_log', array() ) as $e ) {
	if ( ! empty( $e['post_id'] ) ) {
		$log[ (int) $e['post_id'] ] = $e;
	}
}
$cats = array();
foreach ( (array) get_terms( array( 'taxonomy' => 'gd_placecategory', 'hide_empty' => false ) ) as $term ) {
	$cats[ (int) $term->term_id ] = $term->name;
}

$rows = $wpdb->get_results(
	"SELECT d.post_id, d.post_title, d.post_category, d.city, d.region, d.county, d.country, d.zip, d.latitude, d.longitude,
	        d.access_type, d.course_status, d.holes, d.par, d.yardage, d.handicap_certificate, d.handicap_limit, d.dress_code,
	        d.visitor_times, d.visitor_rules, d.green_fee_from, d.green_fee_from_covers, d.price_season, d.prices_checked, d.price_notes,
	        d.pro_shop, d.lessons, d.bar_food, d.accommodation, d.disabled_access, d.par3_course, d.footgolf, d.adventure_golf,
	        d.simulators, d.hire, d.website, d.prices_url, d.source_url, d.source_type, d.last_checked, d.links_wording
	   FROM {$t} d JOIN {$wpdb->posts} p ON p.ID = d.post_id
	  WHERE p.post_type = 'gd_place' AND p.post_status = 'publish'
	  ORDER BY d.post_id",
	ARRAY_A
);

$is_date = static function ( $v ) {
	return (bool) preg_match( '/^\d{4}-\d\d-\d\d$/', trim( (string) $v ) );
};
$money = static function ( $v ) {
	$v = str_replace( array( ',', '£', ' ' ), '', (string) $v );
	return ( is_numeric( $v ) && (float) $v > 0 && (float) $v < 10000 ) ? round( (float) $v, 2 ) : null;
};
$basis = static function ( $covers ) {
	$c = strtolower( (string) $covers );
	$nine = (bool) preg_match( '/\b9\s*holes?\b/', $c );
	$eighteen = (bool) preg_match( '/\b18\s*holes?\b/', $c );
	if ( $nine && ! $eighteen ) {
		return 'nine_hole';
	}
	if ( $eighteen && ! $nine ) {
		return 'eighteen_hole';
	}
	return 'unspecified';
};
$clean = static function ( $v ) {
	$v = trim( wp_strip_all_tags( (string) $v ) );
	return '' === $v ? null : $v;
};
$fac_keys = array( 'pro_shop', 'lessons', 'bar_food', 'accommodation', 'disabled_access', 'par3_course', 'footgolf', 'adventure_golf', 'simulators' );
$styles = array( 'Links', 'Parkland', 'Heathland', 'Moorland', 'Downland', 'Clifftop' );
$today = wp_date( 'Y-m-d' );

$courses = array();
foreach ( $rows as $r ) {
	$id     = (int) $r['post_id'];
	$closed = 'temporarily_closed' === $r['course_status'];
	$unclear = (bool) get_post_meta( $id, '_dirs_unclear', true );
	$season_ended = (bool) get_post_meta( $id, '_dirs_season_ended', true );
	$reopen = (string) get_post_meta( $id, '_dirs_reopen', true );
	$reopen = preg_match( '/(\d{4}-\d\d-\d\d)/', $reopen, $m ) ? $m[1] : null;

	$types = array();
	foreach ( array_filter( array_map( 'intval', explode( ',', (string) $r['post_category'] ) ) ) as $cid ) {
		if ( isset( $cats[ $cid ] ) && 'Uncategorized' !== $cats[ $cid ] ) {
			$types[] = $cats[ $cid ];
		}
	}
	$holes = array_values( array_unique( array_map( 'intval', array_filter( preg_split( '/[^0-9]+/', (string) $r['holes'] ) ) ) ) );
	rsort( $holes );

	$fees = array();
	$fee_ok = ! $closed && ! $unclear; // closed: price hidden on the site; unclear: admin flag, never ranked
	$head = $money( $r['green_fee_from'] );
	if ( $head && ! $closed ) {
		$fees[] = array(
			'kind'              => $basis( $r['green_fee_from_covers'] ),
			'label'             => 'From price',
			'gbp'               => $head,
			'covers'            => $clean( $r['green_fee_from_covers'] ),
			'season'            => $clean( $r['price_season'] ),
			'checked_on'        => $is_date( $r['prices_checked'] ) ? trim( $r['prices_checked'] ) : null,
			'source_url'        => $clean( $log[ $id ]['source'] ?? '' ) ?? $clean( $r['prices_url'] ) ?? $clean( $r['source_url'] ),
			'season_ended'      => $season_ended,
			'is_hand_rechecked' => $fee_ok && ! $season_ended && isset( $log[ $id ] ) && $is_date( $r['prices_checked'] ),
		);
	}
	$cur = $money( get_post_meta( $id, '_dirs_cur_fee', true ) );
	$src = (string) get_post_meta( $id, '_dirs_cur_src', true );
	if ( $cur && ! $closed && preg_match( '/^recheck (\d{4}-\d\d-\d\d)$/', $src, $m ) ) {
		$cov    = $clean( get_post_meta( $id, '_dirs_cur_covers', true ) );
		$fees[] = array(
			'kind'              => $basis( $cov ),
			'label'             => 'Current season',
			'gbp'               => $cur,
			'covers'            => $cov,
			'season'            => $clean( get_post_meta( $id, '_dirs_cur_season', true ) ),
			'checked_on'        => $m[1],
			'source_url'        => $clean( $r['prices_url'] ) ?? $clean( $r['source_url'] ),
			'season_ended'      => false,
			'is_hand_rechecked' => $fee_ok,
		);
	}
	if ( function_exists( 'dirs_nine_fee' ) && ! $closed ) {
		$n9 = dirs_nine_fee( array( 'post_id' => $id, 'website' => $r['website'] ) );
		if ( is_array( $n9 ) && $money( $n9[0] ) ) {
			$fees[] = array(
				'kind'              => 'nine_hole',
				'label'             => '9-hole visitor fee',
				'gbp'               => $money( $n9[0] ),
				'covers'            => '9 holes',
				'season'            => $clean( $n9[3] ?? '' ),
				'checked_on'        => $n9[1],
				'source_url'        => $n9[2],
				'season_ended'      => false,
				'is_hand_rechecked' => $fee_ok,
			);
		}
	}

	// 30 Nov: the club's other published prices (weekend, junior, later seasons) exactly as the listing shows them,
	// so a seasonal or weekday-only fee is never quoted without them. Only for a listing whose fees can be quoted;
	// sentences with an email address, phone number or link are left out (this exporter never exports contacts).
	$fee_details = null;
	if ( $fee_ok ) {
		$notes = (string) ( $r['price_notes'] ?? '' );
		if ( function_exists( 'dirs_note_safe_parts' ) ) {
			$notes = (string) dirs_note_safe_parts( $notes )[0];
		}
		if ( function_exists( 'dirs_price_notes_display' ) ) {
			$vr    = function_exists( 'dirs_venue_row' ) ? dirs_venue_row( $id ) : null;
			$notes = (string) dirs_price_notes_display( $vr ? $vr : $r, $notes );
		}
		$keep = array();
		foreach ( (array) preg_split( '/(?<=[.!?])\s+/', trim( wp_strip_all_tags( $notes ) ) ) as $sentence ) {
			if ( '' === trim( (string) $sentence ) || preg_match( '/@|https?:|www\.|\b0\d{3,4}\s?\d{3}\s?\d{3,4}\b|\+44/i', (string) $sentence ) ) {
				continue;
			}
			$keep[] = trim( (string) $sentence );
		}
		$fee_details = $clean( implode( ' ', $keep ) );
	}

	$fac = array();
	foreach ( $fac_keys as $k ) {
		if ( 'yes' === strtolower( (string) $r[ $k ] ) ) {
			$fac[] = $k;
		}
	}
	foreach ( array_filter( array_map( 'trim', explode( ',', (string) $r['hire'] ) ) ) as $h ) {
		$fac[] = 'hire_' . sanitize_key( $h );
	}
	$zip = strtoupper( trim( (string) $r['zip'] ) );
	$courses[] = array(
		'id'              => $id,
		'name'            => html_entity_decode( (string) $r['post_title'], ENT_QUOTES ),
		'listing_url'     => get_permalink( $id ),
		'official_url'    => $clean( $r['website'] ),
		'holes'           => $holes,
		'par'             => $r['par'] ? (int) $r['par'] : null,
		'types'           => $types,
		'style'           => array_values( array_intersect( $types, $styles ) ),
		'town'            => $clean( $r['city'] ),
		'county'          => $clean( $r['county'] ) ?? $clean( $r['region'] ),
		'country'         => $clean( $r['country'] ),
		'postcode_district' => preg_match( '/^([A-Z]{1,2}[0-9][0-9A-Z]?)\s/', $zip, $m ) ? $m[1] : null,
		'lat'             => is_numeric( $r['latitude'] ) ? round( (float) $r['latitude'], 6 ) : null,
		'lng'             => is_numeric( $r['longitude'] ) ? round( (float) $r['longitude'], 6 ) : null,
		'status'          => $closed ? 'temporarily_closed' : 'open',
		'reopens_on'      => $closed ? $reopen : null,
		'visitor_policy'  => array(
			'access'               => $clean( $r['access_type'] ),
			'times'                => $clean( $r['visitor_times'] ),
			'rules'                => $clean( $r['visitor_rules'] ),
			'handicap_certificate' => $clean( $r['handicap_certificate'] ),
			'dress_code'           => $clean( $r['dress_code'] ),
		),
		'facilities'      => $fac,
		'fees'            => $fees,
		'fee_details'     => $fee_details,
		'last_checked'    => $is_date( $r['last_checked'] ) ? trim( $r['last_checked'] ) : null,
		'source_url'      => $clean( $r['source_url'] ),
		'source_type'     => $clean( $r['source_type'] ),
	);
}

$meta = array(
	'generated_on' => $today,
	'source'       => 'Golf Directory test site (read-only export). Facts checked on each club\'s own website.',
	'count'        => count( $courses ),
);
$flags = JSON_PRETTY_PRINT | JSON_UNESCAPED_SLASHES | JSON_UNESCAPED_UNICODE;
file_put_contents( "$out/courses.json", wp_json_encode( array( 'meta' => $meta, 'courses' => $courses ), $flags ) . "\n" );

// Fixed sample for tests/eval/CI: courses within ~15 miles of Wigan, Fife links, some of Cornwall, Cawdor,
// courses with a hand re-checked fee in those areas, and West Yorkshire courses with a re-checked 9-hole fee. Deterministic (sorted by id), capped.
$near = static function ( $c, $lat, $lng, $mi ) {
	if ( null === $c['lat'] || null === $c['lng'] ) {
		return false;
	}
	$dl = deg2rad( $c['lat'] - $lat );
	$dn = deg2rad( $c['lng'] - $lng );
	$a  = sin( $dl / 2 ) ** 2 + cos( deg2rad( $lat ) ) * cos( deg2rad( $c['lat'] ) ) * sin( $dn / 2 ) ** 2;
	return 3958.8 * 2 * atan2( sqrt( $a ), sqrt( 1 - $a ) ) <= $mi;
};
$pick = array();
foreach ( $courses as $c ) {
	$w = $near( $c, 53.5450, -2.6325, 10 );
	$fife = 'Fife' === $c['county'] && in_array( 'Links', $c['types'], true );
	$corn = 'Cornwall' === $c['county'] && ( $c['id'] % 4 === 0 || array_filter( $c['fees'], fn( $f ) => $f['is_hand_rechecked'] ) );
	$special = 'temporarily_closed' === $c['status'];
	$nine_wy = 'West Yorkshire' === $c['county'] && array_filter( $c['fees'], fn( $f ) => $f['is_hand_rechecked'] && 'nine_hole' === $f['kind'] );
	if ( $w || $fife || $corn || $special || $nine_wy ) {
		$pick[] = $c;
	}
}
$pick = array_slice( $pick, 0, 70 );
$smeta = $meta + array( 'note' => 'Fixed fixture for tests and CI. Regenerate with tools/exporter.' );
$smeta['count'] = count( $pick );
@mkdir( "$out/sample", 0755, true );
file_put_contents( "$out/sample/courses.sample.json", wp_json_encode( array( 'meta' => $smeta, 'courses' => $pick ), $flags ) . "\n" );

// GB postcode centres (OGL v3.0), from the theme's own table.
$pc_file = get_stylesheet_directory() . '/inc/data/uk-postcode-centroids.php';
if ( is_readable( $pc_file ) ) {
	$pc = include $pc_file;
	@mkdir( "$out/geo", 0755, true );
	file_put_contents( "$out/geo/postcode-centroids.json", wp_json_encode( array( 'districts' => $pc['d'] ?? array(), 'sectors' => $pc['s'] ?? array() ), JSON_UNESCAPED_SLASHES ) . "\n" );
}
WP_CLI::success( sprintf( 'Exported %d courses (%d in sample).', count( $courses ), count( $pick ) ) );
