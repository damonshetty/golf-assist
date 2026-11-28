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
	// 0.4.7 (FSR 28 Nov): what the page shows, computed with the theme's own code, for price-from-text-holes,
	// price-season-ended and price-out-of-date-in-seo.
	$vr = function_exists( 'dirs_venue_row' ) ? dirs_venue_row( (int) $r['post_id'] ) : null;
	if ( $vr ) {
		$fp = function_exists( 'dirs_from_price' ) ? dirs_from_price( $vr, array() ) : null;
		if ( $fp ) {
			$r['from_price_display'] = (string) $fp[0];
			$g9                      = is_numeric( $r['green_fee_9'] ?? null ) ? (float) $r['green_fee_9'] : null;
			$r['from_holes_display'] = (string) ( null !== $g9 && abs( $g9 - (float) $fp[0] ) < 0.005 ? 9 : ( function_exists( 'dirs_text_holes' ) ? dirs_text_holes( (string) $fp[2] ) : 0 ) );
		}
		if ( function_exists( 'dirs_price_notes_display' ) && '' !== (string) ( $r['price_notes'] ?? '' ) ) {
			$r['price_notes_display'] = dirs_price_notes_display( $vr, (string) dirs_note_safe_parts( (string) $r['price_notes'] )[0] );
		}
		$se = (string) get_post_meta( (int) $r['post_id'], '_dirs_season_end', true );
		if ( '' !== $se ) {
			$r['season_end'] = $se;
		}
		$old = function_exists( 'dirs_fee_old_info' ) ? dirs_fee_old_info( $vr ) : null;
		if ( $old ) {
			$r['fee_out_of_date'] = $old['note'];
		}
		$r['seo_title']       = function_exists( 'dirs_venue_title_for' ) ? dirs_venue_title_for( $vr ) : '';
		$r['seo_description'] = function_exists( 'dirs_venue_description' ) ? dirs_venue_description( $vr ) : '';
		$r['og_title']        = function_exists( 'dirs_venue_og_title_for' ) ? dirs_venue_og_title_for( $vr ) : '';
		$ld                   = function_exists( 'dirs_venue_jsonld' ) ? dirs_venue_jsonld( $vr ) : array();
		$r['jsonld_price_range'] = is_array( $ld ) ? (string) ( $ld['priceRange'] ?? '' ) . ( isset( $ld['makesOffer']['price'] ) ? ' Offer £' . $ld['makesOffer']['price'] : '' ) : '';
	}
	foreach ( $r as $k => $v ) {
		if ( ( null === $v || '' === $v ) && 'price_notes_display' !== $k ) { // an empty display = the page hides the notes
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
