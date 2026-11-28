<?php
/**
 * Listing data export for the listing data checker (read-only).
 *
 *   wp eval-file tools/listing-check/export-listings.php <out.json>
 *
 * Writes the RAW stored listing fields the site renders (address parts, pin, yardage text, fee fields and their
 * labels, source URLs and checked dates) for every published listing, plus the site name. It only SELECTs.
 * It never exports phone numbers, email addresses, research notes, IPs or owner details.
 */
defined( 'ABSPATH' ) || exit( 1 );
$out = (string) ( $args[0] ?? '' );
if ( '' === $out ) {
	WP_CLI::error( 'Usage: wp eval-file export-listings.php <out.json>' );
}
global $wpdb;
$t    = $wpdb->prefix . 'geodir_gd_place_detail';
$cols = array( 'post_id', 'post_title', 'street', 'city', 'region', 'county', 'country', 'zip', 'latitude', 'longitude',
	'pin_source', 'course_status', 'access_type', 'holes', 'par', 'yardage', 'green_fee_from', 'green_fee_from_covers',
	'green_fee_weekday', 'green_fee_weekend', 'green_fee_9', 'green_fee_twilight', 'green_fee_junior', 'price_season',
	'price_notes', 'prices_checked', 'prices_url', 'source_url', 'source_type', 'last_checked', 'website', 'booking_url' );
$have = $wpdb->get_col( "SHOW COLUMNS FROM {$t}" ); // phpcs:ignore
$cols = array_values( array_intersect( $cols, $have ) );
$rows = $wpdb->get_results( 'SELECT ' . implode( ',', $cols ) . " FROM {$t} WHERE post_status = 'publish' ORDER BY post_id", ARRAY_A ); // phpcs:ignore
$list = array();
foreach ( $rows as $r ) {
	$r['url'] = get_permalink( (int) $r['post_id'] );
	if ( function_exists( 'dirs_addr_join' ) ) { // the address line exactly as the theme renders it (venue.php)
		$r['address_display'] = trim( dirs_addr_join( array( $r['street'] ?? '', $r['city'] ?? '', $r['county'] ?? ( $r['region'] ?? '' ) ) ) . ' ' . trim( (string) ( $r['zip'] ?? '' ) ) );
	}
	foreach ( $r as $k => $v ) {
		if ( null === $v || '' === $v ) {
			unset( $r[ $k ] );
		}
	}
	$list[] = $r;
}
$doc = array(
	'meta'     => array(
		'site_name' => (string) get_option( 'blogname' ),
		'home_url'  => home_url( '/' ),
		'generated' => gmdate( 'c' ),
		'count'     => count( $list ),
	),
	'listings' => $list,
);
file_put_contents( $out, wp_json_encode( $doc, JSON_PRETTY_PRINT | JSON_UNESCAPED_SLASHES | JSON_UNESCAPED_UNICODE ) . "\n" );
WP_CLI::success( count( $list ) . " listings -> {$out}" );
