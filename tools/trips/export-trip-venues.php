<?php
/**
 * Trip-planner venue export for DirectoryKit.Trips (GET /api/trips/plan). Read-only.
 *
 *   wp eval-file tools/trips/export-trip-venues.php <out.json>
 *
 * One record per published listing from an official source. The planner RANKS only on `fee.hand_checked` fees:
 * a fee counts as hand-checked only when prices_checked is a YYYY-MM-DD date (set by fee-recheck-apply.php after a
 * person confirmed it on the club's own price list). Undated / auto-read fees are exported with hand_checked=false
 * so the planner can show them as "not checked yet" but never rank or budget-filter on them.
 * pin_confirmed comes from the theme's dirs_pin_confirmed() (approximate pins are flagged, never hidden).
 * No emails, phones, research notes or people.
 */
defined( 'ABSPATH' ) || exit( 1 );
$out = (string) ( $args[0] ?? '' );
if ( '' === $out ) {
	WP_CLI::error( 'Usage: wp eval-file export-trip-venues.php <out.json>' );
}
global $wpdb;
$t    = $wpdb->prefix . 'geodir_gd_place_detail';
$rows = $wpdb->get_results( "SELECT * FROM {$t} WHERE post_status = 'publish' ORDER BY post_id", ARRAY_A ); // phpcs:ignore
$iso  = function ( $s ) { return preg_match( '/^(\d{4}-\d\d-\d\d)/', trim( (string) $s ), $m ) ? $m[1] : null; };
$num  = function ( $v ) { return ( null !== $v && '' !== $v && is_numeric( $v ) && (float) $v > 0 ) ? round( (float) $v, 2 ) : null; };
$access = array(
	'visitors_welcome'   => 'Visitors welcome',
	'visitors_some_days' => 'Visitors on set days or times only',
	'pay_and_play'       => 'Pay and play: no membership needed',
	'members_only'       => 'Members and their guests only',
	'introduction'       => 'Visitors by introduction only',
);
$list = array();
foreach ( $rows as $r ) {
	if ( 'official_site' !== ( $r['source_type'] ?? '' ) ) {
		continue;
	}
	$src  = (string) ( $r['source_url'] ?: $r['website'] );
	$fees = array();
	foreach ( array( 'green_fee_weekday' => array( 'weekday', '18 holes, weekday' ), 'green_fee_weekend' => array( 'weekend', '18 holes, weekend' ), 'green_fee_9' => array( 'nine', '9 holes' ), 'green_fee_twilight' => array( 'twilight', 'Twilight' ), 'green_fee_from' => array( 'from', 'From' ) ) as $k => $x ) {
		if ( null !== ( $v = $num( $r[ $k ] ) ) ) {
			$fees[] = array( 'kind' => $x[0], 'label' => $x[1], 'amount' => $v );
		}
	}
	$list[] = array(
		'id'            => (string) $r['post_id'],
		'name'          => html_entity_decode( $r['post_title'], ENT_QUOTES ),
		'url'           => get_permalink( (int) $r['post_id'] ),
		'kind'          => function_exists( 'dirs_primary_kind' ) ? dirs_primary_kind( $r ) : 'golf',
		'town'          => (string) $r['city'],
		'lat'           => is_numeric( $r['latitude'] ) ? (float) $r['latitude'] : null,
		'lon'           => is_numeric( $r['longitude'] ) ? (float) $r['longitude'] : null,
		'pin_confirmed' => function_exists( 'dirs_pin_confirmed' ) ? (bool) dirs_pin_confirmed( $r ) : false,
		'status'        => (string) ( $r['course_status'] ?: 'open' ),
		'access'        => (string) $r['access_type'],
		'access_label'  => $access[ $r['access_type'] ] ?? '',
		'source_url'    => $src,
		'checked_on'    => $iso( $r['last_checked'] ),
		'holes'         => (string) $r['holes'],
		'visitor_times' => trim( wp_strip_all_tags( (string) $r['visitor_times'] ) ),
		'booking_url'   => (string) $r['booking_url'],
		'stays'         => (string) $r['stays'],
		'fee'           => array(
			'items'        => $fees,
			'hand_checked' => null !== $iso( $r['prices_checked'] ),
			'checked_on'   => $iso( $r['prices_checked'] ),
			'source_url'   => (string) ( $r['prices_url'] ?: $src ),
			'season'       => (string) $r['price_season'],
			'from_covers'  => (string) $r['green_fee_from_covers'],
		),
	);
}
$doc = array( 'meta' => array( 'site_name' => (string) get_option( 'blogname' ), 'generated' => gmdate( 'Y-m-d' ), 'count' => count( $list ), 'kind_noun' => array( 'golf' => array( 'course', 'courses' ) ) ), 'venues' => $list );
file_put_contents( $out, wp_json_encode( $doc, JSON_PRETTY_PRINT | JSON_UNESCAPED_SLASHES | JSON_UNESCAPED_UNICODE ) . "\n" );
WP_CLI::success( count( $list ) . " venues -> {$out}" );
